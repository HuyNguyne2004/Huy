namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Kiểm tra xem thư mục (hoặc tổ tiên) có đang trong trạng thái bàn giao chưa xác nhận không.
/// </summary>
public interface IHandoverLockGuard
{
    /// <summary>
    /// Ném <see cref="CleanArchCqrs.Application.Common.Exceptions.BusinessRuleException"/> với
    /// <see cref="HandoverMessages.Locked"/> nếu <paramref name="folderId"/> hoặc một tổ tiên
    /// của nó có <c>IsPendingHandover == true</c> và người gọi không được miễn trừ.
    /// <para>
    /// Miễn trừ (EARS-25): DepartmentAdmin của phòng sở hữu Kho chung, hoặc
    /// TenantAdmin quản lý tạm phòng đang vacant Lead.
    /// </para>
    /// <c>null</c> (gốc drive) luôn cho qua.
    /// </summary>
    Task EnsureNotLockedAsync(Guid? folderId, CancellationToken ct);

    /// <summary>
    /// Kiểm tra khóa bàn giao cho thao tác xoá / dọn dẹp. Cho phép thêm trường hợp
    /// <c>DepartmentAdmin</c> sở hữu thư mục bàn giao trên Drive cá nhân của chính mình.
    /// </summary>
    Task EnsureNotLockedForDeleteAsync(Guid? folderId, CancellationToken ct) =>
        EnsureNotLockedAsync(folderId, ct);
}
