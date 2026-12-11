using Azure.Core;
using Azure.Identity;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Drives.Item.Items.Item.CreateUploadSession;
using Microsoft.Graph.Models;
using System.Net.Http;
using System.Text.Json;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public class OneDriveStorageService : IStorageService, IIntentObjectStorage, IMultipartObjectStorage, IRangeObjectStorage, IDirectDownloadStorage, IItemRenameStorage, IStorageTreeOperations
{
    // RetryAfterHandler phai la InnerHandler cua SocketsHttpHandler (pipeline chi gan duoc luc khoi tao
    // HttpClient; khong attach lai sau khi da dung) de RangeClient tu thu lai 429/503 nhu credential OAuth.
    private static readonly HttpClient RangeClient = new(new RetryAfterHandler { InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false } });
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Pipeline rieng cua GraphServiceClient (goi Graph truc tiep: quota, tao folder, tra duong dan cha...).
    /// Da kiem chung bang test (Graph_Retries_429_With_RetryAfter_On_Its_Own): ngay ca voi chuoi handler
    /// mac dinh day du cua Kiota/Graph (GraphClientFactory.Create), SDK KHONG tu thu lai 429/503 —
    /// RetryAfterHandler van can thiet, khong thua (Task 4.5 + fix review cuoi nhanh).
    /// Truoc day ham nay dung "new HttpClient(new RetryAfterHandler(inner))" truc tiep, xoa het chuoi
    /// handler mac dinh cua Kiota (redirect, decode ten tham so, compression, user-agent...). Gio dung
    /// GraphClientFactory.Create(handlers: null, finalHandler: ...) de giu lai chuoi mac dinh do va chi
    /// thay the transport cuoi cung (SocketsHttpHandler) bang ban co boc RetryAfterHandler.
    /// <paramref name="finalHandler"/>/<paramref name="delay"/> chi dung de test thay the transport/khong ngu thuc.
    /// </summary>
    internal static GraphServiceClient CreateGraphClient(TokenCredential credential,
        HttpMessageHandler? finalHandler = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var innerHandler = finalHandler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        var transport = new RetryAfterHandler(innerHandler, delay);
        var httpClient = GraphClientFactory.Create(handlers: null, finalHandler: transport);
        return new GraphServiceClient(httpClient, credential, new[] { "https://graph.microsoft.com/.default" });
    }
    private string? _rangeEtag;
    // Cache duong dan day du cua thu muc cha (theo id) de kiem tra gioi han 400 ky tu OneDrive/SharePoint
    // chi GET Graph mot lan cho moi thu muc cha trong vong doi instance nay, du co nhieu upload vao cung cha.
    private readonly Dictionary<string, string> _parentPathCache = new();
    public async Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
    {
        if (offset < 0 || length <= 0 || offset > long.MaxValue - length) throw new ArgumentOutOfRangeException(nameof(offset));
        var driveId = await GetDriveIdAsync(ct);
        var item = await _graphClient.Drives[driveId].Items[key].GetAsync(cancellationToken: ct);
        if (item?.AdditionalData.TryGetValue("@microsoft.graph.downloadUrl", out var raw) != true
            || raw is not string url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("OneDrive download URL is unavailable.");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
        if (_rangeEtag is not null) request.Headers.TryAddWithoutValidation("If-Match", _rangeEtag);
        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        try
        {
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != System.Net.HttpStatusCode.PartialContent || range?.Unit != "bytes"
                || range.From != offset || range.To != offset + length - 1
                || response.Content.Headers.ContentLength is long body && body != length
                || response.Content.Headers.ContentEncoding.Count != 0)
                throw new InvalidDataException("OneDrive did not honor the exact ZIP byte range.");
            var etag = response.Headers.ETag is { IsWeak: false } tag ? tag.ToString() : null;
            if (_rangeEtag is not null && _rangeEtag != etag) throw new InvalidDataException("OneDrive object changed.");
            _rangeEtag ??= etag;
            return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(await response.Content.ReadAsStreamAsync(ct), length, response);
        }
        catch { response.Dispose(); throw; }
    }
    private readonly GraphServiceClient _graphClient;
    private readonly string? _userEmail;
    private readonly bool _isUserDelegated;
    private string? _cachedDriveId;

    public OneDriveStorageService(string configJson, ILogger? logger = null)
    {
        _httpClient = RangeClient;
        try
        {
            using var doc = ParseJsonSafely(configJson);
            var root = doc.RootElement;

            // Kiểm tra các biến thể viết hoa/thường: client_id hoặc clientId
            string clientId = GetPropertyString(root, "client_id", "clientId") 
                ?? throw new ArgumentException("Thiếu thông tin 'client_id' hoặc 'clientId'.");

            string clientSecret = GetPropertyString(root, "client_secret", "clientSecret") 
                ?? throw new ArgumentException("Thiếu thông tin 'client_secret' hoặc 'clientSecret'.");

            string? tenantId = GetPropertyString(root, "tenant_id", "tenantId");

            // Trường hợp 1: Có refresh_token (OAuth 2.0 User Delegated Flow)
            if (root.TryGetProperty("refresh_token", out var rtProp) && !string.IsNullOrWhiteSpace(rtProp.GetString()))
            {
                var refreshToken = rtProp.GetString()!;
                string? redirectUri = GetPropertyString(root, "redirect_uri", "redirectUri");

                // Đối với token cá nhân MSA, tenant_id bắt buộc là "common" để tránh bị lỗi SPO license
                if (refreshToken.StartsWith("M.", StringComparison.OrdinalIgnoreCase) || refreshToken.Contains("MsaArtifacts", StringComparison.OrdinalIgnoreCase))
                {
                    tenantId = "common";
                }

                var credential = new OneDriveRefreshTokenCredential(clientId, clientSecret, refreshToken, tenantId ?? "common", redirectUri, logger: logger);
                _graphClient = CreateGraphClient(credential);
                _isUserDelegated = true;
            }
            // Trường hợp 2: Client Secret Credential (Daemon / Service Principal Flow)
            else
            {
                if (string.IsNullOrWhiteSpace(tenantId))
                {
                    throw new ArgumentException("Thiếu thông tin 'tenant_id' / 'tenantId' cho chế độ ClientSecretCredential.");
                }

                if (root.TryGetProperty("userEmail", out var emailProp))
                {
                    _userEmail = emailProp.GetString();
                }

                var credential = new ClientSecretCredential(tenantId, clientId, clientSecret);
                _graphClient = CreateGraphClient(credential);
                _isUserDelegated = false;
            }
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Cấu hình OneDrive không hợp lệ: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Overload cho nhánh delegated (user đăng nhập OneDrive cá nhân): client_id/client_secret của app
    /// có thể không còn trong JSON (chỉ refresh_token theo từng provider) — khi đó lấy từ
    /// <paramref name="app"/> (cấu hình server, <c>OneDriveOAuth:ClientId/ClientSecret</c>).
    /// <paramref name="onRefreshTokenRotated"/> được truyền thẳng xuống <see cref="OneDriveRefreshTokenCredential"/>
    /// để ghi lại refresh_token mới xoay vòng.
    /// </summary>
    public OneDriveStorageService(string configJson, OneDriveOAuthSettings app, ILogger? logger = null,
        Func<string, CancellationToken, Task>? onRefreshTokenRotated = null)
    {
        _httpClient = RangeClient;
        try
        {
            using var doc = ParseJsonSafely(configJson);
            var root = doc.RootElement;

            var (clientId, clientSecret) = ResolveCredentials(root, app);
            if (string.IsNullOrWhiteSpace(clientId))
                throw new ArgumentException("Thiếu thông tin 'client_id' hoặc 'clientId'.");
            if (string.IsNullOrWhiteSpace(clientSecret))
                throw new ArgumentException("Thiếu thông tin 'client_secret' hoặc 'clientSecret'.");

            string? tenantId = GetPropertyString(root, "tenant_id", "tenantId");

            // Trường hợp 1: Có refresh_token (OAuth 2.0 User Delegated Flow)
            if (root.TryGetProperty("refresh_token", out var rtProp) && !string.IsNullOrWhiteSpace(rtProp.GetString()))
            {
                var refreshToken = rtProp.GetString()!;
                string? redirectUri = GetPropertyString(root, "redirect_uri", "redirectUri");

                // Đối với token cá nhân MSA, tenant_id bắt buộc là "common" để tránh bị lỗi SPO license
                if (refreshToken.StartsWith("M.", StringComparison.OrdinalIgnoreCase) || refreshToken.Contains("MsaArtifacts", StringComparison.OrdinalIgnoreCase))
                {
                    tenantId = "common";
                }

                var credential = new OneDriveRefreshTokenCredential(clientId, clientSecret, refreshToken,
                    tenantId ?? "common", redirectUri, logger: logger, onRefreshTokenRotated: onRefreshTokenRotated);
                _graphClient = CreateGraphClient(credential);
                _isUserDelegated = true;
            }
            // Trường hợp 2: Client Secret Credential (Daemon / Service Principal Flow)
            else
            {
                if (string.IsNullOrWhiteSpace(tenantId))
                {
                    throw new ArgumentException("Thiếu thông tin 'tenant_id' / 'tenantId' cho chế độ ClientSecretCredential.");
                }

                if (root.TryGetProperty("userEmail", out var emailProp))
                {
                    _userEmail = emailProp.GetString();
                }

                var credential = new ClientSecretCredential(tenantId, clientId, clientSecret);
                _graphClient = CreateGraphClient(credential);
                _isUserDelegated = false;
            }
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Cấu hình OneDrive không hợp lệ: {ex.Message}", ex);
        }
    }

    private static JsonDocument ParseJsonSafely(string configJson)
    {
        try
        {
            return JsonDocument.Parse(configJson);
        }
        catch (JsonException)
        {
            try
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var matches = System.Text.RegularExpressions.Regex.Matches(
                    configJson, 
                    @"""(?<key>[a-zA-Z0-9_-]+)""\s*:\s*""(?<val>[\s\S]*?)""(?=\s*[,}\]])");

                foreach (System.Text.RegularExpressions.Match m in matches)
                {
                    var k = m.Groups["key"].Value;
                    var v = m.Groups["val"].Value
                        .Replace("\r", "")
                        .Replace("\n", "")
                        .Trim();
                    dict[k] = v;
                }

                if (dict.Count > 0)
                {
                    var validJson = JsonSerializer.Serialize(dict);
                    return JsonDocument.Parse(validJson);
                }
            }
            catch
            {
                // Bỏ qua và ném ngoại lệ gốc bên dưới
            }

            throw;
        }
    }

    /// <summary>
    /// R5/R12: server config (OneDriveOAuthSettings) luon thang JSON cho client_id/client_secret — JSON
    /// dan tu trinh duyet khong duoc phep ghi de secret trung tam. JSON chi con dung khi server chua cau
    /// hinh (app rong), de khong pha vo cac luong test/legacy truyen JSON day du. internal de test truc tiep.
    /// </summary>
    internal static (string? ClientId, string? ClientSecret) ResolveCredentials(JsonElement root, OneDriveOAuthSettings app)
    {
        var clientId = app.ClientId ?? GetPropertyString(root, "client_id", "clientId");
        var clientSecret = app.ClientSecret ?? GetPropertyString(root, "client_secret", "clientSecret");
        return (clientId, clientSecret);
    }

    private static string? GetPropertyString(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        return null;
    }

    /// <summary>Injection constructor: supply a pre-built GraphServiceClient with a pre-cached driveId (e.g. for testing).</summary>
    public OneDriveStorageService(GraphServiceClient graphClient, string cachedDriveId)
    {
        _graphClient = graphClient;
        _cachedDriveId = cachedDriveId;
        _isUserDelegated = false;
        _httpClient = RangeClient;
    }

    /// <summary>Injection constructor for testing: supply a pre-built GraphServiceClient, driveId, and custom HttpClient.</summary>
    public OneDriveStorageService(GraphServiceClient graphClient, string cachedDriveId, HttpClient httpClient)
    {
        _graphClient = graphClient;
        _cachedDriveId = cachedDriveId;
        _isUserDelegated = false;
        _httpClient = httpClient;
    }

    /// <summary>Injection constructor for testing the delegated (Me.Drive) branch.</summary>
    public OneDriveStorageService(GraphServiceClient graphClient, string cachedDriveId, HttpClient httpClient, bool isUserDelegated)
    {
        _graphClient = graphClient;
        _cachedDriveId = cachedDriveId;
        _isUserDelegated = isUserDelegated;
        _httpClient = httpClient;
    }

    private async Task<string> GetDriveIdAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_cachedDriveId))
        {
            return _cachedDriveId;
        }

        if (_isUserDelegated)
        {
            var myDrive = await _graphClient.Me.Drive.GetAsync(cancellationToken: cancellationToken);
            _cachedDriveId = myDrive?.Id ?? throw new InvalidOperationException("Không tìm thấy OneDrive của người dùng (Me.Drive).");
        }
        else if (!string.IsNullOrEmpty(_userEmail))
        {
            var userDrive = await _graphClient.Users[_userEmail].Drive.GetAsync(cancellationToken: cancellationToken);
            _cachedDriveId = userDrive?.Id ?? throw new InvalidOperationException($"Không tìm thấy OneDrive của tài khoản '{_userEmail}'.");
        }
        else
        {
            try
            {
                var drives = await _graphClient.Drives.GetAsync(cancellationToken: cancellationToken);
                _cachedDriveId = drives?.Value?.FirstOrDefault()?.Id;
            }
            catch (Exception ex) when (ex.Message.Contains("SPO license", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Tổ chức Azure của bạn không có gói bản quyền doanh nghiệp (SharePoint Online). Đối với tài khoản cá nhân, vui lòng bấm nút 'Đăng nhập Microsoft' ở trên để kết nối tự động qua OAuth2.");
            }

            if (string.IsNullOrEmpty(_cachedDriveId))
            {
                throw new InvalidOperationException("Không tìm thấy Drive mặc định trong tổ chức Azure Entra ID. Vui lòng bấm 'Đăng nhập Microsoft' để kết nối tài khoản cá nhân.");
            }
        }

        return _cachedDriveId;
    }

    public Task<string> UploadFileAsync(
        Stream stream, 
        string fileName, 
        string contentType, 
        string? parentFolderId = null, 
        CancellationToken cancellationToken = default) =>
        UploadFileCoreAsync(stream, fileName, contentType, parentFolderId, true, cancellationToken);

    private async Task<string> UploadFileCoreAsync(Stream stream, string fileName, string contentType,
        string? parentFolderId, bool renameOnConflict, CancellationToken cancellationToken)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        await EnsurePathLengthAsync(driveId, parentFolderId, fileName, cancellationToken);
        string folderId = string.IsNullOrEmpty(parentFolderId) || parentFolderId == "root" ? "root" : parentFolderId;

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        long streamLength = stream.Length;
        const long maxSimpleUploadBytes = 4 * 1024 * 1024; // 4MB

        // 1. Tải lên trực tiếp nếu file <= 4MB
        if (streamLength <= maxSimpleUploadBytes)
        {
            DriveItem? uploadedItem;
            if (folderId == "root")
            {
                uploadedItem = await _graphClient.Drives[driveId].Root
                    .ItemWithPath(fileName).Content
                    .PutAsync(stream, cancellationToken: cancellationToken);
            }
            else
            {
                uploadedItem = await _graphClient.Drives[driveId].Items[folderId]
                    .ItemWithPath(fileName).Content
                    .PutAsync(stream, cancellationToken: cancellationToken);
            }

            return uploadedItem?.Id ?? Guid.NewGuid().ToString();
        }

        // 2. Tải lên phân đoạn (Resumable Chunked Upload) nếu file > 4MB
        var uploadSession = await CreateUploadSessionCoreAsync(fileName, parentFolderId, renameOnConflict, cancellationToken);
        if (uploadSession?.UploadUrl == null)
        {
            throw new InvalidOperationException("Không thể tạo phiên tải lên (Upload Session) với Microsoft OneDrive.");
        }

        // Chunk size 3.2MB (bội số của 320 KiB theo chuẩn Microsoft Graph)
        int maxSliceSize = 320 * 1024 * 10;
        var fileUploadTask = new LargeFileUploadTask<DriveItem>(uploadSession, stream, maxSliceSize, _graphClient.RequestAdapter);
        var uploadResult = await fileUploadTask.UploadAsync(cancellationToken: cancellationToken);

        if (!uploadResult.UploadSucceeded)
        {
            throw new InvalidOperationException("Quá trình tải tệp tin phân đoạn lên OneDrive thất bại.");
        }

        return uploadResult.ItemResponse?.Id ?? Guid.NewGuid().ToString();
    }

    public async Task<string> UploadForIntentAsync(Stream stream, Guid intentId, string contentType,
        string? parentFolderId, CancellationToken cancellationToken)
    {
        await UploadFileCoreAsync(stream, $"dms-legacy-{intentId:N}", contentType,
            parentFolderId, false, cancellationToken);
        var found = await FindIntentObjectsAsync(intentId, parentFolderId, cancellationToken);
        return found.Count == 1 ? found[0]
            : throw new InvalidOperationException("OneDrive upload could not be verified by intent marker.");
    }

    public async Task<IReadOnlyList<string>> FindIntentObjectsAsync(Guid intentId,
        string? parentFolderId, CancellationToken cancellationToken)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        var name = $"dms-legacy-{intentId:N}";
        try
        {
            var item = string.IsNullOrEmpty(parentFolderId) || parentFolderId == "root"
                ? await _graphClient.Drives[driveId].Root.ItemWithPath(name)
                    .GetAsync(cancellationToken: cancellationToken)
                : await _graphClient.Drives[driveId].Items[parentFolderId].ItemWithPath(name)
                    .GetAsync(cancellationToken: cancellationToken);
            return string.IsNullOrEmpty(item?.Id) ? Array.Empty<string>() : new[] { item.Id };
        }
        catch (Microsoft.Kiota.Abstractions.ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            return Array.Empty<string>();
        }
    }

    public async Task<Stream> DownloadFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        var item = await _graphClient.Drives[driveId].Items[storageKey].GetAsync(cancellationToken: cancellationToken);
        if (item == null)
            throw new FileNotFoundException("Không tìm thấy tệp tin trên Microsoft OneDrive.", storageKey);

        if (item.AdditionalData?.TryGetValue("@microsoft.graph.downloadUrl", out var raw) != true
            || raw is not string url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("OneDrive download URL is unavailable.");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentEncoding.Count != 0)
                throw new InvalidDataException("Unexpected content encoding on OneDrive download.");
            var contentLength = response.Content.Headers.ContentLength;
            return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                contentLength,
                response);
        }
        catch { response.Dispose(); throw; }
    }

    public async Task<bool> DeleteFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        try
        {
            var driveId = await GetDriveIdAsync(cancellationToken);
            await _graphClient.Drives[driveId].Items[storageKey]
                .DeleteAsync(cancellationToken: cancellationToken);
            return true;
        }
        catch (Microsoft.Kiota.Abstractions.ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            return true; // 404 = already deleted, treat as success
        }
        catch
        {
            return false;
        }
    }

    public async Task<StorageQuotaDto> GetProviderQuotaAsync(CancellationToken cancellationToken = default)
    {
        Drive? drive;
        string? accountEmail = null;
        if (_isUserDelegated)
        {
            drive = await _graphClient.Me.Drive.GetAsync(cancellationToken: cancellationToken);
            var me = await _graphClient.Me.GetAsync(cancellationToken: cancellationToken);
            accountEmail = string.IsNullOrEmpty(me?.Mail) ? me?.UserPrincipalName : me.Mail;
        }
        else
        {
            var driveId = await GetDriveIdAsync(cancellationToken);
            drive = await _graphClient.Drives[driveId].GetAsync(cancellationToken: cancellationToken);
        }

        // Khong doan dung luong: Graph khong tra ve quota.Total nghia la khong biet gi de bao cao,
        // thay vi gia dinh 1 TB nhu truoc (co the sai lech lon voi tai khoan ca nhan that).
        long total = drive?.Quota?.Total
            ?? throw new InvalidOperationException("Microsoft Graph khong tra ve dung luong (quota.Total) cua OneDrive.");
        long used = drive?.Quota?.Used ?? 0L;
        long available = drive?.Quota?.Remaining ?? Math.Max(0, total - used);

        return new StorageQuotaDto(total, used, available, accountEmail);
    }

    /// <summary>
    /// Nem <see cref="OneDrivePathTooLongException"/> truoc khi goi Graph neu duong dan day du
    /// (thu muc cha + "/" + ten item, da decode) vuot gioi han 400 ky tu cua OneDrive/SharePoint.
    /// </summary>
    private async Task EnsurePathLengthAsync(string driveId, string? parentFolderId, string itemName, CancellationToken cancellationToken)
    {
        var folderId = string.IsNullOrEmpty(parentFolderId) || parentFolderId == "root" ? "root" : parentFolderId;
        var parentPath = await GetParentFullPathAsync(driveId, folderId, cancellationToken);
        var fullLength = parentPath.Length + 1 + itemName.Length;
        if (fullLength > 400)
        {
            throw new OneDrivePathTooLongException(fullLength);
        }
    }

    /// <summary>
    /// Duong dan day du cua chinh thu muc cha (khong phai duong dan cua cha-cua-cha):
    /// <c>driveItem.ParentReference.Path</c> tra ve duong dan cua cha-cua-item, nen phai noi them
    /// ten cua item hien tai (ở day la thu muc cha dang xet). Cache theo id, chi GET mot lan/thu muc cha.
    /// </summary>
    private async Task<string> GetParentFullPathAsync(string driveId, string folderId, CancellationToken cancellationToken)
    {
        if (folderId == "root")
        {
            return string.Empty;
        }

        if (_parentPathCache.TryGetValue(folderId, out var cached))
        {
            return cached;
        }

        var parentItem = await _graphClient.Drives[driveId].Items[folderId].GetAsync(cancellationToken: cancellationToken);
        if (parentItem?.Root != null)
        {
            _parentPathCache[folderId] = string.Empty;
            return string.Empty;
        }
        var grandParentPath = parentItem?.ParentReference?.Path;
        var decoded = string.IsNullOrEmpty(grandParentPath) ? string.Empty : Uri.UnescapeDataString(grandParentPath);
        var fullPath = decoded.TrimEnd('/') + "/" + (parentItem?.Name ?? string.Empty);

        _parentPathCache[folderId] = fullPath;
        return fullPath;
    }

    /// <summary>
    /// T-33: idempotent — tìm folder cùng tên trong cùng thư mục cha trước, chỉ tạo mới khi chưa có.
    /// </summary>
    public async Task<string> CreateFolderAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var existingId = await FindFolderIdByNameAsync(folderName, parentFolderId, cancellationToken);
        if (!string.IsNullOrEmpty(existingId))
        {
            return existingId;
        }

        return await CreateNewFolderAsync(folderName, parentFolderId, cancellationToken);
    }

    /// <summary>
    /// Tra cứu trực tiếp con của thư mục cha theo tên (<c>/items/{parent}:/{name}</c> — cùng cách
    /// <see cref="FindIntentObjectsAsync"/> đang dùng, khớp tên chính xác, không phải phân trang danh sách
    /// children), chỉ nhận item có facet <c>folder</c>. 404 → chưa tồn tại.
    /// </summary>
    public virtual async Task<string?> FindFolderIdByNameAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        try
        {
            var item = string.IsNullOrEmpty(parentFolderId) || parentFolderId == "root"
                ? await _graphClient.Drives[driveId].Root.ItemWithPath(folderName)
                    .GetAsync(cancellationToken: cancellationToken)
                : await _graphClient.Drives[driveId].Items[parentFolderId].ItemWithPath(folderName)
                    .GetAsync(cancellationToken: cancellationToken);
            return item?.Folder != null && !string.IsNullOrEmpty(item.Id) ? item.Id : null;
        }
        catch (Microsoft.Kiota.Abstractions.ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            return null;
        }
    }

    protected virtual async Task<string> CreateNewFolderAsync(string folderName, string? parentFolderId, CancellationToken cancellationToken)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        await EnsurePathLengthAsync(driveId, parentFolderId, folderName, cancellationToken);
        var folderItem = new DriveItem
        {
            Name = folderName,
            Folder = new Folder(),
            AdditionalData = new Dictionary<string, object>
            {
                { "@microsoft.graph.conflictBehavior", "rename" }
            }
        };

        var targetParentId = string.IsNullOrEmpty(parentFolderId) || parentFolderId == "root" ? "root" : parentFolderId;
        var created = await _graphClient.Drives[driveId].Items[targetParentId].Children
            .PostAsync(folderItem, cancellationToken: cancellationToken);

        return created?.Id ?? folderName;
    }

    public async Task<string> CreateUploadSessionUrlAsync(string fileName, string? parentFolderId = null, bool renameOnConflict = true, CancellationToken cancellationToken = default)
    {
        var session = await CreateUploadSessionCoreAsync(fileName, parentFolderId, renameOnConflict, cancellationToken);
        return session.UploadUrl ?? throw new InvalidOperationException("Microsoft Graph did not return an UploadUrl.");
    }

    private async Task<UploadSession> CreateUploadSessionCoreAsync(string fileName, string? parentFolderId, bool renameOnConflict, CancellationToken cancellationToken)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        string folderId = string.IsNullOrEmpty(parentFolderId) || parentFolderId == "root" ? "root" : parentFolderId;

        var uploadSessionRequestBody = new CreateUploadSessionPostRequestBody
        {
            Item = new DriveItemUploadableProperties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "@microsoft.graph.conflictBehavior", renameOnConflict ? "rename" : "fail" }
                }
            }
        };

        UploadSession? uploadSession;
        if (folderId == "root")
        {
            uploadSession = await _graphClient.Drives[driveId].Root
                .ItemWithPath(fileName)
                .CreateUploadSession
                .PostAsync(uploadSessionRequestBody, cancellationToken: cancellationToken);
        }
        else
        {
            uploadSession = await _graphClient.Drives[driveId].Items[folderId]
                .ItemWithPath(fileName)
                .CreateUploadSession
                .PostAsync(uploadSessionRequestBody, cancellationToken: cancellationToken);
        }

        return uploadSession ?? throw new InvalidOperationException("Không thể tạo phiên tải lên (Upload Session) với Microsoft OneDrive.");
    }

    public async Task<string> BeginAsync(string key, string contentType, string? parentFolderId, long sizeBytes, CancellationToken cancellationToken)
    {
        return await CreateUploadSessionUrlAsync(key, parentFolderId, true, cancellationToken);
    }

    /// <summary>
    /// OneDrive không cần đường proxy: URL phiên upload của OneDrive chấp nhận PUT trực tiếp
    /// từ trình duyệt. Client gặp lỗi này thì quay về dùng PresignPartAsync.
    /// </summary>
    public Task<long> UploadPartAsync(string key, string uploadId, Stream content, long offset,
        long contentLength, long totalSize, CancellationToken cancellationToken) =>
        throw new NotSupportedException("PROXY_UPLOAD_NOT_SUPPORTED");

    public Task<Uri> PresignPartAsync(string key, string uploadId, int partNumber,
        TimeSpan lifetime, string? checksumSha256Base64 = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new Uri(uploadId));
    }

    public Task CompleteAsync(string key, string uploadId, IReadOnlyList<MultipartPart> parts,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public async Task AbortAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        if (Uri.TryCreate(uploadId, UriKind.Absolute, out var uri))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
                await RangeClient.SendAsync(request, cancellationToken);
            }
            catch
            {
                // Best effort cleanup
            }
        }
        else
        {
            await DeleteFileAsync(key, cancellationToken);
        }
    }

    public async Task<MultipartObjectInfo?> InspectAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var driveId = await GetDriveIdAsync(cancellationToken);
            var item = await _graphClient.Drives[driveId].Items[key]
                .GetAsync(cancellationToken: cancellationToken);

            if (item == null || item.Deleted != null)
            {
                return null;
            }

            long size = item.Size ?? 0L;
            string contentType = item.File?.MimeType ?? "application/octet-stream";
            return new MultipartObjectInfo(size, contentType);
        }
        catch (Exception ex) when (ex.Message.Contains("itemNotFound", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("404") || ex.Message.Contains("NotFound", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
    }

    public Task<MultipartObjectInfo?> InspectDirectObjectAsync(string oneDriveItemId, CancellationToken cancellationToken)
        => InspectAsync(oneDriveItemId, cancellationToken);

    public Task<IReadOnlyList<IncompleteMultipartUpload>> ListIncompleteAsync(
        DateTimeOffset startedBefore, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<IncompleteMultipartUpload>>(Array.Empty<IncompleteMultipartUpload>());
    }

    public async Task<UploadProgress> GetProgressAsync(string key, string uploadId, long declaredSize, CancellationToken ct)
    {
        // For OneDrive resumable sessions: GET uploadUrl to get nextExpectedRanges
        if (!Uri.TryCreate(uploadId, UriKind.Absolute, out var uri))
            return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UploadProgress(declaredSize, Array.Empty<MultipartPart>(), true);
            if (!response.IsSuccessStatusCode)
                return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("nextExpectedRanges", out var ranges)
                && ranges.GetArrayLength() > 0)
            {
                var first = ranges[0].GetString() ?? "0-";
                var dash = first.IndexOf('-');
                if (dash > 0 && long.TryParse(first[..dash], out var received))
                    return new UploadProgress(received, Array.Empty<MultipartPart>(), false);
            }
            return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
        }
        catch
        {
            return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
        }
    }

    public async Task<ResolvedObject?> ResolveCompletedAsync(string key, string uploadId, long declaredSize, CancellationToken ct)
    {
        // For OneDrive, the key is a path like "objects/tenant/file/version/guid/name".
        // Items[key] only accepts item IDs, so we use Root.ItemWithPath(key) to address by path.
        try
        {
            var driveId = await GetDriveIdAsync(ct);
            var item = await _graphClient.Drives[driveId].Root.ItemWithPath(key).GetAsync(cancellationToken: ct);
            if (item == null || item.Deleted != null) return null;
            var size = item.Size ?? 0L;
            var contentType = item.File?.MimeType ?? "application/octet-stream";
            var hash = item.File?.Hashes?.QuickXorHash;
            // Return item.Id (the real OneDrive item ID) as the resolved object key
            return new ResolvedObject(item.Id!, size, contentType, hash);
        }
        catch (Exception ex) when (ex.GetType().Name.Contains("ODataError")
            || ex.GetType().Name.Contains("ApiException"))
        {
            return null;
        }
        catch (Exception ex) when (ex.Message.Contains("itemNotFound", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("404") || ex.Message.Contains("NotFound", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
    }

    public async Task MoveItemAsync(string itemId, string newParentFolderId, CancellationToken cancellationToken = default)
    {
        var driveId = await GetDriveIdAsync(cancellationToken);
        var patchItem = new DriveItem
        {
            ParentReference = new ItemReference { Id = newParentFolderId }
        };
        await _graphClient.Drives[driveId].Items[itemId]
            .PatchAsync(patchItem, cancellationToken: cancellationToken);
    }

    public async Task<StorageTreeItem> InspectTreeItemAsync(string id, CancellationToken ct)
    {
        var driveId = await GetDriveIdAsync(ct);
        DriveItem? item;
        try
        {
            item = id == "root"
                ? await _graphClient.Drives[driveId].Root.GetAsync(cancellationToken: ct)
                : await _graphClient.Drives[driveId].Items[id].GetAsync(cancellationToken: ct);
        }
        catch (Microsoft.Kiota.Abstractions.ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            throw new InvalidOperationException("STORAGE_TREE_ITEM_UNAVAILABLE", ex);
        }

        if (item is null || item.Deleted != null || string.IsNullOrEmpty(item.Id))
            throw new InvalidOperationException("STORAGE_TREE_ITEM_UNAVAILABLE");

        var parentId = item.Root != null ? null : item.ParentReference?.Id;
        return new StorageTreeItem(item.Id, parentId, item.Name ?? string.Empty, item.Folder != null || item.Root != null);
    }

    public async Task<IReadOnlyList<StorageTreeItem>> ListTreeChildrenAsync(string folderId, CancellationToken ct)
    {
        var driveId = await GetDriveIdAsync(ct);
        var children = new List<StorageTreeItem>();
        var page = await _graphClient.Drives[driveId].Items[folderId].Children
            .GetAsync(cancellationToken: ct);
        while (page is not null)
        {
            if (page.Value is not null)
            {
                foreach (var child in page.Value)
                {
                    if (child.Deleted != null || string.IsNullOrEmpty(child.Id)) continue;
                    children.Add(new StorageTreeItem(child.Id, folderId, child.Name ?? string.Empty, child.Folder != null));
                    if (children.Count > 10000)
                        throw new InvalidOperationException("STORAGE_TREE_LIMIT_EXCEEDED");
                }
            }
            if (string.IsNullOrEmpty(page.OdataNextLink)) break;
            page = await _graphClient.Drives[driveId].Items[folderId].Children
                .WithUrl(page.OdataNextLink)
                .GetAsync(cancellationToken: ct);
        }
        return children;
    }

    public async Task RelocateTreeItemAsync(string id, string parentId, string name, CancellationToken ct)
    {
        var before = await InspectTreeItemAsync(id, ct);
        var parent = await InspectTreeItemAsync(parentId, ct);
        if (!parent.IsFolder) throw new InvalidOperationException("STORAGE_DESTINATION_NOT_FOLDER");
        if (before.ParentId == parentId && before.Name == name) return;
        var driveId = await GetDriveIdAsync(ct);
        await EnsurePathLengthAsync(driveId, parentId, name, ct);
        var patch = new DriveItem();
        if (before.Name != name) patch.Name = name;
        if (before.ParentId != parentId) patch.ParentReference = new ItemReference { Id = parentId };
        await _graphClient.Drives[driveId].Items[id].PatchAsync(patch, cancellationToken: ct);
    }

    public async Task DeleteFolderAsync(string folderId, CancellationToken cancellationToken = default)
    {
        try
        {
            var driveId = await GetDriveIdAsync(cancellationToken);
            await _graphClient.Drives[driveId].Items[folderId]
                .DeleteAsync(cancellationToken: cancellationToken);
        }
        catch (Microsoft.Kiota.Abstractions.ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            // 404 = folder already gone, treat as success
        }
    }

    // IDirectDownloadStorage — returns the @microsoft.graph.downloadUrl for the file
    public async Task<CleanArchCqrs.Application.Common.Models.Files.ObjectReadAccess?> CreateDownloadUrlAsync(
        string key, string fileName, TimeSpan lifetime, CancellationToken ct)
    {
        var driveId = await GetDriveIdAsync(ct);
        var item = await _graphClient.Drives[driveId].Items[key].GetAsync(cancellationToken: ct);
        if (item?.AdditionalData.TryGetValue("@microsoft.graph.downloadUrl", out var raw) != true
            || raw is not string url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo))
            return null;
        // OneDrive download URLs are short-lived (~1 hour) and cannot be extended
        var expiresAt = DateTimeOffset.UtcNow.Add(TimeSpan.FromMinutes(55));
        return new CleanArchCqrs.Application.Common.Models.Files.ObjectReadAccess(uri, expiresAt, true);
    }

    // IItemRenameStorage — renames the OneDrive item using Graph PATCH
    public async Task RenameItemAsync(string key, string newName, CancellationToken ct)
    {
        var driveId = await GetDriveIdAsync(ct);
        var patchItem = new DriveItem { Name = newName };
        await _graphClient.Drives[driveId].Items[key]
            .PatchAsync(patchItem, cancellationToken: ct);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
