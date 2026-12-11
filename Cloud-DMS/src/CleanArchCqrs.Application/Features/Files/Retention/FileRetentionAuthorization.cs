using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Retention;

/// <summary>
/// Kiểm tra quyền xem/chỉnh sửa thời hạn lưu trữ tệp tin (Owner, chủ My Drive hiện tại sau bàn giao, hoặc DepartmentAdmin với Kho chung phòng).
/// @ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-05
/// </summary>
public static class FileRetentionAuthorization
{
    public static async Task<bool> CanManageRetentionAsync(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        FileEntry file,
        CancellationToken cancellationToken)
    {
        var currentUserId = currentUserService.UserId;
        var currentTenantId = currentUserService.TenantId;
        if (!currentUserId.HasValue || !currentTenantId.HasValue)
            return false;

        if (file.TenantId != currentTenantId.Value)
            return false;

        if (file.OwnerId == currentUserId.Value
            || (file.DriveKind == DriveKind.Personal && file.DriveOwnerId == currentUserId.Value))
            return true;

        var roles = currentUserService.Roles;
        if (file.DriveKind == DriveKind.DepartmentShared &&
            (roles.Contains("DepartmentAdmin") || string.Equals(currentUserService.Role, "DepartmentAdmin", StringComparison.OrdinalIgnoreCase)))
        {
            var deptId = currentUserService.DepartmentId;
            if (!deptId.HasValue)
            {
                deptId = await context.Users.AsNoTracking()
                    .Where(u => u.Id == currentUserId.Value && u.TenantId == currentTenantId.Value && u.IsActive)
                    .Select(u => u.DepartmentId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (deptId.HasValue && deptId.Value == file.DriveOwnerId)
                return true;
        }

        return false;
    }
}
