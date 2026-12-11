using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Common.Authorization;

public static class FileSharingPolicy
{
    /// <summary>@ears .sdd/features/user/share-file/SPEC.md#EARS-06</summary>
    public const string TenantAdminExcluded = "TenantAdmin không được tham gia chia sẻ tài liệu.";

    public static Task<bool> IsTenantAdminAsync(IApplicationDbContext db, Guid userId, CancellationToken ct) =>
        db.UserRoles.IgnoreQueryFilters().AnyAsync(ur => ur.UserId == userId
            && ur.Role.Name == "TenantAdmin", ct);

    public static async Task<bool> CanManageFileAsync(IApplicationDbContext db, FileAccessContext context,
        FileEntry file, CancellationToken ct)
    {
        if (file.TenantId != context.TenantId || file.IsDeleted || file.Lifecycle != FileLifecycle.Active
            || await IsTenantAdminAsync(db, context.Actor.UserId, ct)) return false;
        // Preserve personal-file ownership. Historical authorship does not confer
        // management rights after a file has moved into a department's shared drive.
        if (file.DriveKind == DriveKind.Personal) return file.OwnerId == context.Actor.UserId;
        if (file.DriveKind != DriveKind.DepartmentShared) return false;

        var actor = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(u =>
            u.Id == context.Actor.UserId && u.TenantId == context.TenantId && u.IsActive, ct);
        if (actor?.DepartmentId is not Guid departmentId || file.DriveOwnerId != departmentId
            || (file.DepartmentId.HasValue && file.DepartmentId != departmentId)) return false;
        return await db.UserRoles.IgnoreQueryFilters().AnyAsync(ur => ur.UserId == actor.Id
                && ur.Role.Name == "DepartmentAdmin", ct)
            && await db.Departments.IgnoreQueryFilters().AnyAsync(d => d.Id == departmentId
                && d.TenantId == context.TenantId && d.IsActive, ct);
    }
}
