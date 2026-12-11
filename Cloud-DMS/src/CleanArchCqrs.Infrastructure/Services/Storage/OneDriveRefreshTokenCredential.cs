using Azure.Core;
using System.Net;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public class OneDriveRefreshTokenCredential : TokenCredential
{
    // Quyết định của dự án: chỉ hỗ trợ tài khoản Microsoft cá nhân — một tenant, một scope,
    // không còn vòng thử nhiều tổ hợp tenant/scope như trước.
    private const string TenantSegment = "consumers";
    // offline_access: giu cho Microsoft tra refresh_token moi moi lan (R1 rotation). User.Read: can cho
    // _graphClient.Me.GetAsync() trong GetProviderQuotaAsync (sync hourly + verify luc connect).
    private const string Scope = "offline_access https://graph.microsoft.com/Files.ReadWrite https://graph.microsoft.com/User.Read";
    // Giữ nguyên định dạng URL đầy đủ như Scope cũ của file này (khác định dạng ngắn "User.Read" bên
    // ExchangeOneDriveCodeCommand — cả hai đều hợp lệ với endpoint /consumers/.../token).

    private readonly string _clientId;
    private readonly string _clientSecret;
    private readonly HttpClient _httpClient;
    private readonly ILogger? _logger;
    private readonly Func<string, CancellationToken, Task>? _onRefreshTokenRotated;
    private string _refreshToken;
    private AccessToken _cachedToken;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    private readonly string? _redirectUri;

    public OneDriveRefreshTokenCredential(
        string clientId,
        string clientSecret,
        string refreshToken,
        string? tenantId = null,
        string? redirectUri = null,
        HttpClient? httpClient = null,
        ILogger? logger = null,
        Func<string, CancellationToken, Task>? onRefreshTokenRotated = null)
    {
        _clientId = clientId;
        _clientSecret = clientSecret;
        _logger = logger;
        _onRefreshTokenRotated = onRefreshTokenRotated;

        var cleanedRt = refreshToken?.Trim() ?? string.Empty;
        if (cleanedRt.Contains('%'))
        {
            try { cleanedRt = Uri.UnescapeDataString(cleanedRt); } catch { }
        }
        _refreshToken = cleanedRt;
        _redirectUri = redirectUri;
        // tenantId không còn ảnh hưởng tới endpoint gọi — luôn dùng "consumers" (xem TenantSegment).
        _httpClient = httpClient ?? new HttpClient(new RetryAfterHandler());
    }

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        // Azure SDK có thể gọi API đồng bộ này từ một pipeline đồng bộ. Nếu token còn
        // hiệu lực trong cache, trả về ngay không cần nhảy thread. Chỉ khi cần làm mới
        // thật (cache miss, phải chờ semaphore + gọi HTTP tới Microsoft) mới chạy tác vụ
        // trên một thread riêng (Task.Run) rồi block chờ nó — tránh deadlock khi có
        // SynchronizationContext, và không block trực tiếp trên thread gọi vào trong
        // suốt thời gian chờ semaphore/HTTP.
        if (!string.IsNullOrEmpty(_cachedToken.Token) && DateTimeOffset.UtcNow < _cachedToken.ExpiresOn.AddMinutes(-5))
        {
            return _cachedToken;
        }

        return Task.Run(() => GetTokenAsync(requestContext, cancellationToken).AsTask(), cancellationToken)
            .GetAwaiter()
            .GetResult();
    }

    public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_cachedToken.Token) && DateTimeOffset.UtcNow < _cachedToken.ExpiresOn.AddMinutes(-5))
        {
            return _cachedToken;
        }

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrEmpty(_cachedToken.Token) && DateTimeOffset.UtcNow < _cachedToken.ExpiresOn.AddMinutes(-5))
            {
                return _cachedToken;
            }

            var tokenEndpoint = $"https://login.microsoftonline.com/{TenantSegment}/oauth2/v2.0/token";
            var bodyParams = new Dictionary<string, string>
            {
                { "client_id", _clientId.Trim() },
                { "grant_type", "refresh_token" },
                { "refresh_token", _refreshToken.Trim() },
                { "scope", Scope }
            };

            if (!string.IsNullOrWhiteSpace(_clientSecret))
            {
                bodyParams["client_secret"] = _clientSecret.Trim();
            }

            if (!string.IsNullOrWhiteSpace(_redirectUri))
            {
                bodyParams["redirect_uri"] = _redirectUri.Trim();
            }

            HttpResponseMessage response;
            string content;
            try
            {
                using var formContent = new FormUrlEncodedContent(bodyParams);
                response = await _httpClient.PostAsync(tokenEndpoint, formContent, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                _logger?.LogError(ex, "OneDrive token refresh failed with a transport error");
                throw new OneDriveTransientAuthException(null);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger?.LogError(ex, "OneDrive token refresh timed out");
                throw new OneDriveTransientAuthException(null);
            }

            using (response)
            {
                content = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    // Nội dung lỗi thô từ Microsoft Graph OAuth chỉ ghi log phía server,
                    // không đưa vào exception.Message để tránh rò rỉ chi tiết provider ra
                    // client qua các catch(Exception ex) trả ex.Message ở controller.
                    _logger?.LogError(
                        "OneDrive token refresh failed with status {StatusCode}: {RawContent}",
                        response.StatusCode,
                        content);

                    throw OneDriveAuthErrorClassifier.Classify(response.StatusCode, content, response.Headers.RetryAfter?.Delta);
                }

                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                var accessToken = root.GetProperty("access_token").GetString()!;
                var expiresIn = root.GetProperty("expires_in").GetInt32();

                _cachedToken = new AccessToken(accessToken, DateTimeOffset.UtcNow.AddSeconds(expiresIn));

                if (root.TryGetProperty("refresh_token", out var newRefreshToken))
                {
                    var newRt = newRefreshToken.GetString();
                    if (!string.IsNullOrEmpty(newRt) && !string.Equals(newRt, _refreshToken, StringComparison.Ordinal))
                    {
                        _refreshToken = newRt;

                        if (_onRefreshTokenRotated is not null)
                        {
                            try
                            {
                                await _onRefreshTokenRotated(newRt, cancellationToken);
                            }
                            catch (Exception ex)
                            {
                                // Báo token mới chỉ là best-effort: không được làm fail việc lấy access
                                // token vì caller đã có token hợp lệ trong tay (_cachedToken đã set ở trên).
                                _logger?.LogError(ex, "Failed to report rotated OneDrive refresh token");
                            }
                        }
                    }
                }

                return _cachedToken;
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }
}
