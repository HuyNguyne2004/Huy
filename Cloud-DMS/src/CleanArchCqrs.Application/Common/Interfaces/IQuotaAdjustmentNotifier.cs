namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Phạm vi đối tượng bị điều chỉnh dung lượng quota trực tiếp giữa các role.
/// </summary>
public enum QuotaAdjustmentScope
{
    Tenant = 1,
    Department = 2,
    User = 3,
    DepartmentShared = 4
}

/// <summary>
/// Thông tin mô tả một lần điều chỉnh dung lượng quota trực tiếp (tăng hoặc giảm) để phát thông báo.
/// </summary>
public sealed record QuotaAdjustmentNotification(
    QuotaAdjustmentScope Scope,
    Guid TargetId,
    string TargetName,
    long OldQuotaBytes,
    long NewQuotaBytes,
    Guid? ActorUserId,
    string? ActorName,
    Guid? DepartmentId = null,
    string? DepartmentName = null,
    Guid? TenantId = null,
    string? TenantName = null,
    string? Reason = null);

/// <summary>
/// Service gửi thông báo In-App + SignalR Realtime + Email khi quota được điều chỉnh trực tiếp giữa các role.
/// </summary>
public interface IQuotaAdjustmentNotifier
{
    Task NotifyQuotaAdjustedAsync(
        QuotaAdjustmentNotification notification,
        CancellationToken cancellationToken = default);
}
