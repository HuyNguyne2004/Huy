using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Đi ngược chuỗi ParentFolderId; ném lỗi nếu bất kỳ thư mục nào có IsPendingHandover
/// và người gọi không được miễn trừ theo EARS-25.
/// </summary>
public sealed class HandoverLockGuard(
    IApplicationDbContext db,
    ICurrentUserService currentUserService) : IHandoverLockGuard
{
    public Task EnsureNotLockedAsync(Guid? folderId, CancellationToken ct) =>
        EnsureNotLockedCoreAsync(folderId, allowPersonalDeptAdminDelete: false, ct);

    public Task EnsureNotLockedForDeleteAsync(Guid? folderId, CancellationToken ct) =>
        EnsureNotLockedCoreAsync(folderId, allowPersonalDeptAdminDelete: true, ct);

    private async Task EnsureNotLockedCoreAsync(Guid? folderId, bool allowPersonalDeptAdminDelete, CancellationToken ct)
    {
        var current = folderId;
        var seen = new HashSet<Guid>();

        while (current.HasValue)
        {
            if (!seen.Add(current.Value))
                break;

            var folder = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == current.Value, ct);

            if (folder is null)
                break;

            if (folder.IsPendingHandover)
            {
                if (await IsManagementBypassAsync(folder, allowPersonalDeptAdminDelete, ct))
                    return;

                throw new BusinessRuleException(HandoverMessages.Locked);
            }

            current = folder.ParentFolderId;
        }
    }

    /// <summary>
    /// EARS-25: DepartmentAdmin cùng phòng hoặc TenantAdmin quản lý tạm được miễn trừ khóa ghi
    /// trên Kho chung; khi xoá/dọn dẹp, DepartmentAdmin cũng được miễn trừ trên thư mục bàn giao
    /// thuộc Drive cá nhân của chính mình.
    /// </summary>
    private async Task<bool> IsManagementBypassAsync(
        Domain.Entities.Folder handoverFolder,
        bool allowPersonalDeptAdminDelete,
        CancellationToken ct)
    {
        var userId = currentUserService.UserId;
        if (!userId.HasValue) return false;

        var user = await db.Users.AsNoTracking()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null) return false;

        var isDeptAdminRole = user.UserRoles.Any(ur => ur.Role.Name == "DepartmentAdmin");

        if (handoverFolder.DriveKind == DriveKind.Personal)
        {
            return allowPersonalDeptAdminDelete
                   && isDeptAdminRole
                   && handoverFolder.DriveOwnerId == userId.Value;
        }

        if (handoverFolder.DriveKind != DriveKind.DepartmentShared) return false;

        var departmentId = handoverFolder.DriveOwnerId;

        return isDeptAdminRole && user.DepartmentId == departmentId;
    }
}
