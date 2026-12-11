using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class Notification : BaseEntity
{
    public Guid RecipientUserId { get; set; }
    public User Recipient { get; set; } = null!;

    public NotificationChannel Channel { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;

    public NotificationType Type { get; set; } = NotificationType.General;

    public bool IsRead { get; set; }
    public DateTime? ReadAt { get; set; }

    public Guid? RelatedQuotaRequestId { get; set; }

    /// <summary>Tệp tin liên quan tới thông báo (ví dụ: tệp sắp/đã hết hạn) để FE điều hướng trực tiếp.</summary>
    public Guid? RelatedFileId { get; set; }
}
