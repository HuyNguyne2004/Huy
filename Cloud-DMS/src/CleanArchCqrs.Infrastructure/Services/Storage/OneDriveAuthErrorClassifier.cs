using System.Net;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public static class OneDriveAuthErrorClassifier
{
    public static OneDriveAuthException Classify(HttpStatusCode status, string? body, TimeSpan? retryAfter)
    {
        var code = (int)status;
        if (code == 429 || code >= 500)
            return new OneDriveTransientAuthException(retryAfter);

        var error = ReadErrorCode(body);
        return error switch
        {
            "invalid_grant" or "interaction_required" => new OneDriveReauthRequiredException(error),
            "invalid_client" or "unauthorized_client" => new OneDriveAppConfigException(error),
            _ => new OneDriveUnknownAuthException(code)
        };
    }

    // Chỉ đọc trường "error"; JSON hỏng, thân rỗng hoặc thiếu trường đều trả null (không ném).
    private static string? ReadErrorCode(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String)
            {
                return error.GetString();
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }
}
