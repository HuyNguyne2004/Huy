using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.AuditLogs;

/// <summary>Department-local events and actors, excluding higher-level administrators.</summary>
public static class DepartmentAuditVisibility
{
    public static IQueryable<AuditLog> ForDepartmentAdmin(this IQueryable<AuditLog> logs,
        IApplicationDbContext db, Guid tenantId, Guid departmentId)
    {
        if (tenantId == Guid.Empty || departmentId == Guid.Empty)
            return logs.Where(_ => false);

        var visibleActors = db.Users.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && u.DepartmentId == departmentId
                && !u.UserRoles.Any(ur => ur.Role.Name == "SystemAdmin" || ur.Role.Name == "Admin"
                    || ur.Role.Name == "TenantAdmin"))
            .Select(u => u.Id);

        // Keep department-scoped automated events; no attribution implies no broader scope.
        return logs.Where(a => a.TenantId == tenantId && a.DepartmentId == departmentId
            && (!a.UserId.HasValue || visibleActors.Contains(a.UserId.Value)));
    }
}
