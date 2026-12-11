using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Gửi thông báo hệ thống (in-app + email best-effort) tới một danh sách người nhận.
/// </summary>
public interface ISystemNotifier
{
    /// <summary>Best-effort realtime push of already committed notifications; never sends SMTP.</summary>
    Task PublishRealtimeAsync(IReadOnlyCollection<Notification> notifications, CancellationToken ct = default) => Task.CompletedTask;
    /// <summary>
    /// Tạo một <see cref="Notification"/> (InApp) cho mỗi người nhận, lưu một lần duy nhất,
    /// đồng thời lưu ý định gửi email để worker xử lý, rồi đẩy realtime best-effort.
    /// </summary>
    Task NotifyAsync(
        IReadOnlyCollection<User> recipients,
        string title,
        string content,
        NotificationType type,
        CancellationToken ct = default);

    /// <summary>
    /// EARS-27: như trên nhưng cho phép tắt email. <paramref name="sendEmail"/> = <c>false</c>
    /// chỉ tạo thông báo in-app (nhân sự mới chưa kích hoạt).
    /// </summary>
    Task NotifyAsync(
        IReadOnlyCollection<User> recipients,
        string title,
        string content,
        NotificationType type,
        bool sendEmail,
        CancellationToken ct = default);
}
