namespace CleanArchCqrs.Application.Common.Utils;

/// <summary>
/// Định dạng thời gian hiển thị cho người dùng theo múi giờ cấu hình (mặc định giờ Việt Nam).
/// Nếu không resolve được múi giờ, fallback về UTC và ghi rõ hậu tố.
/// </summary>
public static class DisplayTime
{
    public const string DefaultTimeZoneId = "Asia/Ho_Chi_Minh";

    public static string FormatDateTime(DateTimeOffset value, string? timeZoneId = null)
    {
        var tz = Resolve(timeZoneId);
        return tz is null
            ? value.UtcDateTime.ToString("dd/MM/yyyy HH:mm") + " UTC"
            : TimeZoneInfo.ConvertTime(value, tz).ToString("dd/MM/yyyy HH:mm") + " (giờ VN)";
    }

    public static string FormatDate(DateTimeOffset value, string? timeZoneId = null)
    {
        var tz = Resolve(timeZoneId);
        return tz is null
            ? value.UtcDateTime.ToString("dd/MM/yyyy")
            : TimeZoneInfo.ConvertTime(value, tz).ToString("dd/MM/yyyy");
    }

    private static TimeZoneInfo? Resolve(string? timeZoneId)
    {
        var id = string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZoneId : timeZoneId;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch
        {
            // Fallback cho môi trường Windows khi không nhận trực tiếp IANA ID "Asia/Ho_Chi_Minh"
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(windowsId);
                }
                catch
                {
                    // Ignore
                }
            }

            if (string.Equals(id, DefaultTimeZoneId, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time");
                }
                catch
                {
                    // Ignore
                }
            }

            return null;
        }
    }
}
