using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeGoogleDriveCode;

public record ExchangeGoogleDriveCodeCommand(
    string? ClientId,
    string? ClientSecret,
    string Code,
    string RedirectUri,
    string? ProviderName = null
) : IRequest<ExchangeGoogleDriveCodeResult>;

public record ExchangeGoogleDriveCodeResult(
    bool Success,
    string Message,
    long TotalCapacityBytes = 0,
    long UsedCapacityBytes = 0,
    long AvailableCapacityBytes = 0,
    long LatencyMs = 0,
    string? AccountEmail = null
);

public class ExchangeGoogleDriveCodeCommandHandler : IRequestHandler<ExchangeGoogleDriveCodeCommand, ExchangeGoogleDriveCodeResult>
{
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IApplicationDbContext _context;
    private readonly IAesEncryptionService _aesEncryptionService;
    private readonly IConfiguration _configuration;
    private static readonly HttpClient _httpClient = new();

    public ExchangeGoogleDriveCodeCommandHandler(
        IStorageServiceFactory storageServiceFactory,
        IApplicationDbContext context,
        IAesEncryptionService aesEncryptionService,
        IConfiguration configuration)
    {
        _storageServiceFactory = storageServiceFactory;
        _context = context;
        _aesEncryptionService = aesEncryptionService;
        _configuration = configuration;
    }

    public async Task<ExchangeGoogleDriveCodeResult> Handle(ExchangeGoogleDriveCodeCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var clientId = !string.IsNullOrWhiteSpace(request.ClientId)
                ? request.ClientId.Trim()
                : _configuration["GoogleDriveOAuth:ClientId"] ?? _configuration["GoogleOidc:ClientId"];

            var clientSecret = !string.IsNullOrWhiteSpace(request.ClientSecret)
                ? request.ClientSecret.Trim()
                : _configuration["GoogleDriveOAuth:ClientSecret"] ?? _configuration["GoogleOidc:ClientSecret"];

            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            {
                return new ExchangeGoogleDriveCodeResult(
                    Success: false,
                    Message: "Chưa cấu hình Google OAuth Client ID / Client Secret trên hệ thống hoặc trong biểu mẫu."
                );
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();

            // 1. Đổi Authorization Code lấy Access Token & Refresh Token từ Google OAuth2
            var tokenEndpoint = "https://oauth2.googleapis.com/token";
            var bodyParams = new Dictionary<string, string>
            {
                { "client_id", clientId },
                { "client_secret", clientSecret },
                { "grant_type", "authorization_code" },
                { "code", request.Code.Trim() },
                { "redirect_uri", request.RedirectUri.Trim() }
            };

            using var formContent = new FormUrlEncodedContent(bodyParams);
            using var response = await _httpClient.PostAsync(tokenEndpoint, formContent, cancellationToken);
            var content = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new ExchangeGoogleDriveCodeResult(
                    Success: false,
                    Message: $"Lỗi xác thực mã với Google ({response.StatusCode}): {content}"
                );
            }

            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            var refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;

            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                return new ExchangeGoogleDriveCodeResult(
                    Success: false,
                    Message: "Google không trả về Refresh Token. Vui lòng đảm bảo đã cấp quyền với access_type=offline & prompt=consent."
                );
            }

            // 2. Tạo config JSON chuẩn hoá cho GoogleDriveStorageService
            var configObject = new
            {
                client_id = clientId,
                client_secret = clientSecret,
                refresh_token = refreshToken
            };
            var configJson = JsonSerializer.Serialize(configObject, new JsonSerializerOptions { WriteIndented = true });

            // 3. Test kết nối thực tế và lấy Quota
            var storageService = _storageServiceFactory.CreateServiceFromRawConfig(StorageProviderType.GoogleDrive, configJson);
            using var adapterLease = storageService as IDisposable;
            var quota = await storageService.GetProviderQuotaAsync(cancellationToken);
            sw.Stop();

            // 4. Lưu an toàn vào CSDL với mã hóa AES-256
            var encryptedConfig = _aesEncryptionService.Encrypt(configJson);
            var providerName = string.IsNullOrWhiteSpace(request.ProviderName)
                ? (string.IsNullOrWhiteSpace(quota.AccountEmail) ? "Google Drive" : $"Google Drive ({quota.AccountEmail})")
                : request.ProviderName.Trim();

            var existingProvider = !string.IsNullOrWhiteSpace(quota.AccountEmail)
                ? await _context.StorageProviders.FirstOrDefaultAsync(
                    p => p.Type == StorageProviderType.GoogleDrive && p.AccountEmail == quota.AccountEmail,
                    cancellationToken)
                : await _context.StorageProviders.FirstOrDefaultAsync(
                    p => p.Type == StorageProviderType.GoogleDrive && p.Name == providerName,
                    cancellationToken);

            if (existingProvider != null)
            {
                existingProvider.ConfigEncrypted = encryptedConfig;
                existingProvider.TotalCapacityBytes = quota.TotalCapacityBytes;
                existingProvider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, existingProvider.UsedCapacityBytes);
                existingProvider.AccountEmail = quota.AccountEmail ?? existingProvider.AccountEmail;
                existingProvider.IsActive = true;
                existingProvider.Status = "Connected";
                existingProvider.LastSyncAt = DateTime.UtcNow;

                if (string.IsNullOrWhiteSpace(existingProvider.RootFolderId))
                {
                    existingProvider.RootFolderId = await storageService.CreateFolderAsync("CloudDMS_Root", null, cancellationToken);
                }
            }
            else
            {
                var rootFolderId = await storageService.CreateFolderAsync("CloudDMS_Root", null, cancellationToken);
                var newProvider = new StorageProvider(
                    name: providerName,
                    type: StorageProviderType.GoogleDrive,
                    configEncrypted: encryptedConfig,
                    totalCapacityBytes: quota.TotalCapacityBytes,
                    usedCapacityBytes: 0,
                    rootFolderId: rootFolderId
                )
                {
                    ExternalUsedBytes = quota.UsedCapacityBytes,
                    AccountEmail = quota.AccountEmail,
                    IsActive = true,
                    Status = "Connected",
                    LastSyncAt = DateTime.UtcNow
                };
                _context.StorageProviders.Add(newProvider);
            }

            await _context.SaveChangesAsync(cancellationToken);

            return new ExchangeGoogleDriveCodeResult(
                Success: true,
                Message: "Đăng nhập, kiểm tra và kết nối Google Drive thành công!",
                TotalCapacityBytes: quota.TotalCapacityBytes,
                UsedCapacityBytes: quota.UsedCapacityBytes,
                AvailableCapacityBytes: quota.AvailableCapacityBytes,
                LatencyMs: sw.ElapsedMilliseconds,
                AccountEmail: quota.AccountEmail
            );
        }
        catch (Exception ex)
        {
            return new ExchangeGoogleDriveCodeResult(
                Success: false,
                Message: $"Lỗi xử lý kết nối Google Drive: {ex.Message}"
            );
        }
    }
}
