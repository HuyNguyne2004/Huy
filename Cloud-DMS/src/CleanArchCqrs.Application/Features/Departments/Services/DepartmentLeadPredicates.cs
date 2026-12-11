using System.Linq.Expressions;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Departments.Services;

/// <summary>
/// Shared EF-translatable predicates for "phòng đang có Trưởng phòng đang hoạt động".
/// Used by <see cref="QuotaApproverRouting"/>.
/// </summary>
public static class DepartmentLeadPredicates
{
    private const string Sys = QuotaAccountRoles.SystemAdmin;
    private const string Ten = QuotaAccountRoles.TenantAdmin;
    private const string Dep = QuotaAccountRoles.DepartmentAdmin;

    /// <summary>
    /// Returns an EF-translatable expression: user IsActive, highest role == DepartmentAdmin,
    /// and DepartmentId == <paramref name="departmentId"/>.
    /// </summary>
    public static Expression<Func<User, bool>> IsActiveLeadOf(Guid departmentId) =>
        u => u.IsActive
             && u.DepartmentId == departmentId
             && !u.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
             && u.UserRoles.Any(ur => ur.Role.Name == Dep);

    /// <summary>
    /// Returns an EF-translatable expression: user IsActive, highest role == DepartmentAdmin,
    /// TenantId == <paramref name="tenantId"/> (no department filter).
    /// Used by <see cref="QuotaApproverRouting"/> to find all leads in a tenant.
    /// </summary>
    public static Expression<Func<User, bool>> IsActiveLeadInTenant(Guid? tenantId) =>
        u => u.IsActive
             && u.TenantId == tenantId
             && !u.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
             && u.UserRoles.Any(ur => ur.Role.Name == Dep);
}
