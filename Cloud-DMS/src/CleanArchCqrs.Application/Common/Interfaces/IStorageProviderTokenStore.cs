namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Lưu refresh_token đã xoay vòng (do Microsoft Graph cấp lại) trở lại config đã mã hoá của
/// storage provider trong DB. Dùng bởi callback onRefreshTokenRotated của OneDriveRefreshTokenCredential.
/// </summary>
public interface IStorageProviderTokenStore
{
    Task SaveRefreshTokenAsync(Guid providerId, string refreshToken, CancellationToken ct);
}
