using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeOneDriveCode;

public record ExchangeOneDriveCodeCommand(
    string Code,
    string RedirectUri,
    string CodeVerifier,
    string? ProviderName = null,
    Guid? ReconnectProviderId = null
) : IRequest<ExchangeOneDriveCodeResult>;

public record ExchangeOneDriveCodeResult(
    bool Success,
    string Message,
    long TotalCapacityBytes = 0,
    long UsedCapacityBytes = 0,
    long AvailableCapacityBytes = 0,
    long LatencyMs = 0,
    string? AccountEmail = null,
    Guid? ProviderId = null
);

public class ExchangeOneDriveCodeCommandHandler : IRequestHandler<ExchangeOneDriveCodeCommand, ExchangeOneDriveCodeResult>
{
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IApplicationDbContext _context;
    private readonly IAesEncryptionService _aesEncryptionService;
    private readonly IConfiguration _configuration;
    private readonly HttpClient _httpClient;
    private static readonly HttpClient _defaultHttpClient = new();

    public ExchangeOneDriveCodeCommandHandler(
        IStorageServiceFactory storageServiceFactory,
        IApplicationDbContext context,
        IAesEncryptionService aesEncryptionService,
        IConfiguration configuration,
        HttpClient? httpClient = null)
    {
        _storageServiceFactory = storageServiceFactory;
        _context = context;
        _aesEncryptionService = aesEncryptionService;
        _configuration = configuration;
        _httpClient = httpClient ?? _defaultHttpClient;
    }

    public async Task<ExchangeOneDriveCodeResult> Handle(ExchangeOneDriveCodeCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var settings = OneDriveOAuthSettings.From(_configuration);
            if (!settings.IsConfigured)
            {
                return new ExchangeOneDriveCodeResult(
                    Success: false,
                    Message: "Chưa cấu hình OneDriveOAuth:ClientId / ClientSecret trên máy chủ."
                );
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();

            // 1. Gửi Authorization Code lên Microsoft Identity Platform (endpoint consumers: tài khoản MSA cá nhân)
            var tokenEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
            var bodyParams = new Dictionary<string, string>
            {
                { "client_id", settings.ClientId!.Trim() },
                { "client_secret", settings.ClientSecret!.Trim() },
                { "grant_type", "authorization_code" },
                { "code", request.Code.Trim() },
                { "redirect_uri", request.RedirectUri.Trim() },
                { "code_verifier", request.CodeVerifier.Trim() },
                { "scope", "offline_access Files.ReadWrite User.Read" }
            };

            using var formContent = new FormUrlEncodedContent(bodyParams);
            using var response = await _httpClient.PostAsync(tokenEndpoint, formContent, cancellationToken);
            var content = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new ExchangeOneDriveCodeResult(
                    Success: false,
                    Message: $"Lỗi xác thực mã với Microsoft ({response.StatusCode}): {content}"
                );
            }

            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            var refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;

            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                return new ExchangeOneDriveCodeResult(
                    Success: false,
                    Message: "Microsoft không trả về Refresh Token. Vui lòng đảm bảo đã cấp quyền 'offline_access'."
                );
            }

            // 2. Test kết nối thực tế (dùng client_id/secret server-side) để lấy quota + email tài khoản
            var testConfigObject = new
            {
                client_id = settings.ClientId!.Trim(),
                client_secret = settings.ClientSecret!.Trim(),
                refresh_token = refreshToken,
                tenant_id = "common"
            };
            var testConfigJson = JsonSerializer.Serialize(testConfigObject, new JsonSerializerOptions { WriteIndented = true });

            // RT0 (refreshToken vừa đổi code) có thể bị OneDriveRefreshTokenCredential xoay vòng ngay trong
            // lần verify này (R1: không tái dùng token cũ) — bắt callback để lưu RT1 thay vì RT0 đã tiêu.
            string? rotatedRefreshToken = null;
            var storageService = _storageServiceFactory.CreateOneDriveServiceForVerification(testConfigJson,
                onRefreshTokenRotated: (rt, _) => { rotatedRefreshToken = rt; return Task.CompletedTask; });
            using var adapterLease = storageService as IDisposable;
            var quota = await storageService.GetProviderQuotaAsync(cancellationToken);
            sw.Stop();

            if (!string.IsNullOrWhiteSpace(rotatedRefreshToken))
            {
                refreshToken = rotatedRefreshToken;
            }

            var accountEmail = quota.AccountEmail?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(accountEmail))
            {
                return new ExchangeOneDriveCodeResult(
                    Success: false,
                    Message: "Microsoft không trả về email tài khoản OneDrive."
                );
            }

            // 3. Config lưu CSDL: KHÔNG bao giờ chứa client_secret (đọc server-side từ OneDriveOAuthSettings mỗi lần dùng)
            var persistedConfigObject = new
            {
                refresh_token = refreshToken,
                tenant_id = "common"
            };
            var configJson = JsonSerializer.Serialize(persistedConfigObject, new JsonSerializerOptions { WriteIndented = true });
            var encryptedConfig = _aesEncryptionService.Encrypt(configJson);

            StorageProvider? existingProvider;
            if (request.ReconnectProviderId.HasValue)
            {
                existingProvider = await _context.StorageProviders
                    .FirstOrDefaultAsync(p => p.Id == request.ReconnectProviderId.Value
                        && p.Type == StorageProviderType.OneDrive, cancellationToken);

                if (existingProvider == null)
                {
                    return new ExchangeOneDriveCodeResult(
                        Success: false,
                        Message: $"Không tìm thấy Storage Provider với Id {request.ReconnectProviderId.Value} để kết nối lại."
                    );
                }

                var expectedEmail = existingProvider.AccountEmail?.Trim().ToLowerInvariant();
                if (!string.Equals(expectedEmail, accountEmail, StringComparison.Ordinal))
                {
                    return new ExchangeOneDriveCodeResult(
                        Success: false,
                        Message: $"Tài khoản đăng nhập ({accountEmail}) không khớp với tài khoản cần kết nối lại ({expectedEmail})."
                    );
                }

                existingProvider.ConfigEncrypted = encryptedConfig;
                existingProvider.TotalCapacityBytes = quota.TotalCapacityBytes;
                existingProvider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, existingProvider.UsedCapacityBytes);
                existingProvider.IsActive = true;
                existingProvider.Status = StorageProviderStatus.Connected;
                existingProvider.LastSyncAt = DateTime.UtcNow;
            }
            else
            {
                existingProvider = await _context.StorageProviders.FirstOrDefaultAsync(
                    p => p.Type == StorageProviderType.OneDrive && p.AccountEmail == accountEmail,
                    cancellationToken);

                if (existingProvider != null)
                {
                    existingProvider.ConfigEncrypted = encryptedConfig;
                    existingProvider.TotalCapacityBytes = quota.TotalCapacityBytes;
                    existingProvider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, existingProvider.UsedCapacityBytes);
                    existingProvider.IsActive = true;
                    existingProvider.Status = StorageProviderStatus.Connected;
                    existingProvider.LastSyncAt = DateTime.UtcNow;

                    if (string.IsNullOrWhiteSpace(existingProvider.RootFolderId))
                    {
                        existingProvider.RootFolderId = await storageService.CreateFolderAsync("CloudDMS_Root", null, cancellationToken);
                    }
                }
                else
                {
                    var providerName = string.IsNullOrWhiteSpace(request.ProviderName)
                        ? $"Microsoft OneDrive ({accountEmail})"
                        : request.ProviderName.Trim();
                    var rootFolderId = await storageService.CreateFolderAsync("CloudDMS_Root", null, cancellationToken);

                    existingProvider = new StorageProvider(
                        name: providerName,
                        type: StorageProviderType.OneDrive,
                        configEncrypted: encryptedConfig,
                        totalCapacityBytes: quota.TotalCapacityBytes,
                        usedCapacityBytes: 0,
                        rootFolderId: rootFolderId)
                    {
                        ExternalUsedBytes = quota.UsedCapacityBytes,
                        AccountEmail = accountEmail,
                        IsActive = true,
                        Status = StorageProviderStatus.Connected,
                        LastSyncAt = DateTime.UtcNow
                    };
                    _context.StorageProviders.Add(existingProvider);
                }
            }

            await _context.SaveChangesAsync(cancellationToken);

            return new ExchangeOneDriveCodeResult(
                Success: true,
                Message: "Đăng nhập, kiểm tra và kết nối OneDrive thành công!",
                TotalCapacityBytes: quota.TotalCapacityBytes,
                UsedCapacityBytes: quota.UsedCapacityBytes,
                AvailableCapacityBytes: quota.AvailableCapacityBytes,
                LatencyMs: sw.ElapsedMilliseconds,
                AccountEmail: accountEmail,
                ProviderId: existingProvider.Id
            );
        }
        catch (Exception ex)
        {
            return new ExchangeOneDriveCodeResult(
                Success: false,
                Message: $"Lỗi xử lý kết nối OneDrive: {ex.Message}"
            );
        }
    }
}
