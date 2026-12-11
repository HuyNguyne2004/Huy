namespace CleanArchCqrs.Domain.Common;

/// <summary>
/// Hằng số mặc định liên quan đến drive.
/// </summary>
public static class DriveDefaults
{
    /// <summary>
    /// Số ngày giữ lại tệp/thư mục trong thùng rác trước khi xóa vĩnh viễn.
    /// </summary>
    public const int TrashRetentionDays = 30;

    /// <summary>
    /// Số ngày gia hạn tạm khi khôi phục một tệp đã hết hạn từ thùng rác,
    /// để tránh tệp bị đưa lại thùng rác ngay ở chu kỳ quét kế tiếp.
    /// </summary>
    public const int RestoreGraceDays = 7;
}
