using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Domain.Entities;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Profile;

public sealed record OrganizationInformationDto(Guid Id, string Code, string Name, string? Description);
public sealed record GetOwnOrganizationInformationQuery(bool Department) : IRequest<OrganizationInformationDto>;
public sealed record UpdateOwnOrganizationInformationCommand(bool Department, string Name, string? Description)
    : IRequest<OrganizationInformationDto>;

public sealed class UpdateOwnOrganizationInformationValidator : AbstractValidator<UpdateOwnOrganizationInformationCommand>
{
    public UpdateOwnOrganizationInformationValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(500);
    }
}

internal static class OrganizationInformationAccess
{
    public static async Task<User> ActorAsync(IApplicationDbContext db, ICurrentUserService current,
        bool department, CancellationToken ct)
    {
        var role = department ? "DepartmentAdmin" : "TenantAdmin";
        var actor = await db.Users.Include(u => u.UserRoles).ThenInclude(r => r.Role)
            .SingleOrDefaultAsync(u => u.Id == current.UserId && u.IsActive, ct);
        // Read membership from the live user row, never accept an organization/owner ID from the body.
        if (actor is null || current.Role != role || !actor.UserRoles.Any(r => r.Role.Name == role)
            || !actor.TenantId.HasValue || department && !actor.DepartmentId.HasValue)
            throw new ForbiddenAccessException();
        if (!await db.Tenants.AnyAsync(t => t.Id == actor.TenantId && t.IsActive, ct))
            throw new ForbiddenAccessException();
        return actor;
    }

    public static async Task<(Tenant? Tenant, Department? Department)> LoadAsync(IApplicationDbContext db,
        User actor, bool department, CancellationToken ct)
    {
        if (department)
        {
            var entity = await db.Departments.SingleOrDefaultAsync(d => d.Id == actor.DepartmentId
                && d.TenantId == actor.TenantId && d.IsActive, ct) ?? throw new KeyNotFoundException();
            return (null, entity);
        }
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == actor.TenantId && t.IsActive, ct)
            ?? throw new KeyNotFoundException();
        return (tenant, null);
    }

    public static OrganizationInformationDto Dto((Tenant? Tenant, Department? Department) value) => value.Department is { } d
        ? new(d.Id, d.Code, d.Name, d.Description)
        : new(value.Tenant!.Id, value.Tenant.Code, value.Tenant.Name, value.Tenant.Description);
}

public sealed class GetOwnOrganizationInformationHandler(IApplicationDbContext db, ICurrentUserService current)
    : IRequestHandler<GetOwnOrganizationInformationQuery, OrganizationInformationDto>
{
    public async Task<OrganizationInformationDto> Handle(GetOwnOrganizationInformationQuery request, CancellationToken ct)
    {
        var actor = await OrganizationInformationAccess.ActorAsync(db, current, request.Department, ct);
        return OrganizationInformationAccess.Dto(await OrganizationInformationAccess.LoadAsync(db, actor, request.Department, ct));
    }
}

public sealed class UpdateOwnOrganizationInformationHandler(IApplicationDbContext db, ICurrentUserService current)
    : IRequestHandler<UpdateOwnOrganizationInformationCommand, OrganizationInformationDto>
{
    public async Task<OrganizationInformationDto> Handle(UpdateOwnOrganizationInformationCommand request, CancellationToken ct)
    {
        var actor = await OrganizationInformationAccess.ActorAsync(db, current, request.Department, ct);
        var entities = await OrganizationInformationAccess.LoadAsync(db, actor, request.Department, ct);
        var name = request.Name.Trim();
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (entities.Department is { } d) { d.Name = name; d.Description = description; d.SetUpdatedAt(); }
        if (entities.Tenant is { } t) { t.Name = name; t.Description = description; t.SetUpdatedAt(); }
        var result = OrganizationInformationAccess.Dto(entities);
        db.AuditLogs.Add(new AuditLog { TenantId = actor.TenantId, UserId = actor.Id,
            DepartmentId = request.Department ? actor.DepartmentId : null,
            Action = "UpdateOrganizationInformation", EntityName = request.Department ? "Department" : "Tenant",
            EntityId = result.Id, Details = "Updated display name and description." });
        await db.SaveChangesAsync(ct);
        return result;
    }
}
