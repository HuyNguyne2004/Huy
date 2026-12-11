using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Application.Common.Models;

/// <summary>
/// Client id/secret của chính app OneDrive OAuth (không phải refresh_token theo từng provider),
/// đọc từ cấu hình server — không bao giờ nhận từ request/browser. Cùng quy ước với GoogleDriveOAuth.
/// </summary>
public sealed record OneDriveOAuthSettings(string? ClientId, string? ClientSecret, DateOnly? SecretExpiresOn)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    public static OneDriveOAuthSettings From(IConfiguration c)
    {
        var clientId = c["OneDriveOAuth:ClientId"];
        var clientSecret = c["OneDriveOAuth:ClientSecret"];
        DateOnly? expiresOn = DateOnly.TryParse(c["OneDriveOAuth:SecretExpiresOn"], out var parsed) ? parsed : null;
        return new OneDriveOAuthSettings(clientId, clientSecret, expiresOn);
    }
}
