using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.AuditLogs;

/// <summary>TenantAdmin sees tenant-local activity, excluding SystemAdmin accounts and foreign-tenant actors.</summary>
public static class TenantAuditVisibility
{
    public static IQueryable<AuditLog> ForTenantAdmin(this IQueryable<AuditLog> logs,
        IApplicationDbContext db, Guid tenantId)
    {
        if (tenantId == Guid.Empty)
            return logs.Where(_ => false);

        // AuditLog.UserId identifies the actor, not the entity targeted by the action.
        // Exclude a SystemAdmin even when that account also has a tenant-local role.
        var visibleActors = db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenantId
            && !u.UserRoles.Any(ur => ur.Role.Name == "SystemAdmin" || ur.Role.Name == "Admin"))
            .Select(u => u.Id);

        // Tenant-scoped automated events have no user actor. Global/foreign events remain excluded.
        return logs.Where(a => a.TenantId == tenantId
            && (!a.UserId.HasValue || visibleActors.Contains(a.UserId.Value)));
    }
}
