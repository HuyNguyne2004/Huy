namespace CleanArchCqrs.Domain.Enums;

public enum NotificationType
{
    General = 0,
    QuotaRequest = 1,
    QuotaLocked = 2,
    QuotaUnlocked = 3,
    StorageProviderAlert = 4,
    FileExpiring = 5,
    FileExpiredBinned = 6,

    /// <summary>Thông báo người tiếp nhận về tài liệu được bàn giao (EARS-27, offboard-employee v2.0.0).</summary>
    HandoverReceived = 7,

    /// <summary>Thông báo khi hạn mức lưu trữ được cấp/tăng trực tiếp bởi quản trị viên.</summary>
    QuotaIncreased = 8,

    /// <summary>Thông báo khi hạn mức lưu trữ bị giảm/thu hồi trực tiếp bởi quản trị viên.</summary>
    QuotaDecreased = 9,

    /// <summary>Thông báo approver: người xin đã chỉnh sửa nội dung request đang Pending.</summary>
    QuotaRequestUpdated = 10
}
