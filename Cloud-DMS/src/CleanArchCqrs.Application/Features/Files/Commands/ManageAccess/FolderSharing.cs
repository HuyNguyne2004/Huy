using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;

public static class FolderSharing
{
    public static async Task RequireOwnerAsync(IApplicationDbContext db, FileAccessContext context, Guid id, CancellationToken ct)
    {
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct)) throw new AuthorizationChangedException();
        var actor = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == context.Actor.UserId && u.TenantId == context.TenantId && u.IsActive, ct);
        if (actor is null) throw new AuthorizationChangedException();
        var managesSharedDrive = actor.DepartmentId.HasValue
            && await db.UserRoles.IgnoreQueryFilters().AnyAsync(ur => ur.UserId == actor.Id && ur.Role.Name == "DepartmentAdmin", ct)
            && await db.Departments.IgnoreQueryFilters().AnyAsync(d => d.Id == actor.DepartmentId
                && d.TenantId == context.TenantId && d.IsActive, ct);
        // DepartmentShared ownership is management of the department drive, not the
        // historical author retained on offboarded folders. Viewer grants never qualify.
        if (!await db.Folders.IgnoreQueryFilters().AnyAsync(f => f.Id == id && f.TenantId == context.TenantId
            && !f.IsDeleted && (f.DriveKind == DriveKind.Personal && f.DriveOwnerId == actor.Id
                || managesSharedDrive && f.DriveKind == DriveKind.DepartmentShared && f.DriveOwnerId == actor.DepartmentId
                    && (!f.DepartmentId.HasValue || f.DepartmentId == actor.DepartmentId)), ct))
            throw new AuthorizationChangedException();
    }
}

public sealed record ShareFolderCommand(Guid FolderId, string? Email, string Role, DateTimeOffset? ExpiresAt,
    Guid? RevokeRecipientId, string IdempotencyKey) : IRequest<MutationReceipt>;

public sealed class ShareFolderCommandHandler(IApplicationDbContext db, IFileAccessContextResolver resolver, ISender sender)
    : IRequestHandler<ShareFolderCommand, MutationReceipt>
{
    public async Task<MutationReceipt> Handle(ShareFolderCommand request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        await FolderSharing.RequireOwnerAsync(db, context, request.FolderId, ct);
        var email = request.Email?.Trim().ToLowerInvariant();
        if (!request.RevokeRecipientId.HasValue && (string.IsNullOrEmpty(email) || email.Length > 254
            || request.Role is not ("Viewer" or "Editor"))) throw new ArgumentException("Invalid folder share.");
        var recipient = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(u => u.TenantId == context.TenantId
            && (request.RevokeRecipientId.HasValue ? u.Id == request.RevokeRecipientId.Value : u.Email.ToLower() == email), ct);
        if (recipient is null || recipient.Id == context.Actor.UserId || !request.RevokeRecipientId.HasValue
            && (!recipient.IsActive || await FileSharingPolicy.IsTenantAdminAsync(db, recipient.Id, ct)))
            throw new AuthorizationChangedException();
        return await sender.Send(new ManageAccessCommand(request.RevokeRecipientId.HasValue
            ? AccessMutationKind.RevokeFolderGrant : AccessMutationKind.UpsertFolderGrant,
            request.FolderId, recipient.Id, PrincipalKind.User, request.Role == "Editor" ? ResourceRole.Editor : ResourceRole.Viewer,
            request.ExpiresAt, null, request.IdempotencyKey), ct);
    }
}
