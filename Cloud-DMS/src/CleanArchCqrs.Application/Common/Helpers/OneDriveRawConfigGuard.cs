using System.Text.Json;

namespace CleanArchCqrs.Application.Common.Helpers;

/// <summary>
/// R5/R12: JSON thô dán từ trình duyệt (nút "Cập nhật Token / Chứng chỉ") không được phép mang
/// client_id/client_secret của OneDrive — secret trung tâm (OneDriveOAuth:ClientId/ClientSecret)
/// phải luôn thắng. Dùng ở ba command: Update/Test/Connect StorageProvider trước khi gọi
/// CreateServiceFromRawConfig cho OneDrive.
/// </summary>
public static class OneDriveRawConfigGuard
{
    public static bool ContainsClientCredentials(string rawConfigJson)
    {
        if (string.IsNullOrWhiteSpace(rawConfigJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(rawConfigJson);
            var root = doc.RootElement;
            return HasProperty(root, "client_id") || HasProperty(root, "clientId")
                || HasProperty(root, "client_secret") || HasProperty(root, "clientSecret");
        }
        catch (JsonException)
        {
            // Không parse được JSON chuẩn: để luồng gọi CreateServiceFromRawConfig xử lý lỗi cấu hình như cũ.
            return false;
        }
    }

    private static bool HasProperty(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out _);
}
