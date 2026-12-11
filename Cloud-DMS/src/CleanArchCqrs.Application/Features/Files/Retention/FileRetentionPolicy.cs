using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Application.Features.Files.Retention;

/// <summary>
/// Quy chuẩn tính toán và kiểm định thời hạn lưu trữ tệp tin do người tải lên quyết định.
/// @ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-01
/// </summary>
public static class FileRetentionPolicy
{
    public const int DefaultRetentionDays = 30;
    public const int MaxRetentionDays = 3650;
    public const string InvalidRetentionDaysMessage = "Số ngày lưu trữ tệp tin phải từ 1 đến 3650 ngày.";

    public static string GetInvalidRetentionDaysMessage(int maxDays) => $"Số ngày lưu trữ tệp tin phải từ 1 đến {maxDays} ngày.";

    public static int ResolveDefaultDays(IConfiguration? configuration)
    {
        return int.TryParse(configuration?["RetentionSettings:DefaultRetentionDays"], out var cfgDays) && cfgDays > 0
            ? Math.Min(cfgDays, ResolveMaxDays(configuration))
            : DefaultRetentionDays;
    }

    public static int ResolveMaxDays(IConfiguration? configuration)
    {
        return int.TryParse(configuration?["RetentionSettings:MaxRetentionDays"], out var cfgMax) && cfgMax > 0
            ? cfgMax
            : MaxRetentionDays;
    }

    public static bool IsValidRetentionDays(int days, IConfiguration? configuration = null)
        => days >= 1 && days <= ResolveMaxDays(configuration);

    public static int ResolveDays(int? requestedDays, IConfiguration? configuration)
    {
        if (requestedDays.HasValue && requestedDays.Value > 0)
            return requestedDays.Value;

        return ResolveDefaultDays(configuration);
    }

    public static DateTimeOffset ComputeExpiresAt(int retentionDays, DateTimeOffset? nowUtc = null)
        => (nowUtc ?? DateTimeOffset.UtcNow).AddDays(retentionDays);
}
