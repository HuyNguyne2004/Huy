using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;

public record FileShareRecipientDto(Guid RecipientId, string Email, string Name, string Role, DateTime? ExpiresAt);
public record GetFileSharesQuery(Guid FileId, bool Folder = false) : IRequest<Result<List<FileShareRecipientDto>>>, ISensitiveReadRequest;

public class GetFileSharesQueryHandler(IApplicationDbContext db, IFileAccessContextResolver resolver)
    : IRequestHandler<GetFileSharesQuery, Result<List<FileShareRecipientDto>>>
{
    /// <summary>@ears .sdd/features/user/share-file/SPEC.md#EARS-01</summary>
    public async Task<Result<List<FileShareRecipientDto>>> Handle(GetFileSharesQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<List<FileShareRecipientDto>>.Failure(FileSharingPolicy.TenantAdminExcluded);
        if (request.Folder)
        {
            await Commands.ManageAccess.FolderSharing.RequireOwnerAsync(db, context, request.FileId, ct);
            var nowOffset = DateTimeOffset.UtcNow;
            var rows = await (from grant in db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
                join recipient in db.Users.IgnoreQueryFilters().AsNoTracking() on grant.PrincipalId equals recipient.Id
                where grant.TenantId == context.TenantId && recipient.TenantId == context.TenantId
                    && grant.ResourceKind == ResourceKind.Folder && grant.ResourceId == request.FileId
                    && grant.PrincipalKind == PrincipalKind.User && (!grant.ExpiresAt.HasValue || grant.ExpiresAt > nowOffset)
                orderby recipient.Email
                select new { recipient.Id, recipient.Email, recipient.FirstName, recipient.LastName, grant.Role, grant.ExpiresAt }).ToListAsync(ct);
            return Result<List<FileShareRecipientDto>>.Success(rows.Select(r => new FileShareRecipientDto(
                r.Id, r.Email, r.FirstName + " " + r.LastName, r.Role.ToString(), r.ExpiresAt?.UtcDateTime)).ToList());
        }
        var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f =>
            f.Id == request.FileId && f.TenantId == context.TenantId && !f.IsDeleted
            && f.Lifecycle == FileLifecycle.Active, ct);
        if (file is null) return Result<List<FileShareRecipientDto>>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");
        if (!await FileSharingPolicy.CanManageFileAsync(db, context, file, ct))
            return Result<List<FileShareRecipientDto>>.Failure("Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ.");

        var now = DateTime.UtcNow;
        var recipients = await (from share in db.FileShares.IgnoreQueryFilters().AsNoTracking()
            join user in db.Users.IgnoreQueryFilters().AsNoTracking() on share.SharedWithUserId equals user.Id
            where share.FileEntryId == file.Id && user.TenantId == context.TenantId
                && share.CanRead && (!share.ExpiresAt.HasValue || share.ExpiresAt > now)
            orderby user.Email
            select new FileShareRecipientDto(user.Id, user.Email, user.FirstName + " " + user.LastName,
                share.CanWrite ? "Editor" : "Viewer", share.ExpiresAt)).ToListAsync(ct);
        var modern = await (from grant in db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
            join user in db.Users.IgnoreQueryFilters().AsNoTracking() on grant.PrincipalId equals user.Id
            where grant.TenantId == context.TenantId && grant.ResourceKind == ResourceKind.File
                && grant.ResourceId == file.Id && grant.PrincipalKind == PrincipalKind.User
                && user.TenantId == context.TenantId
                && (!grant.ExpiresAt.HasValue || grant.ExpiresAt > DateTimeOffset.UtcNow)
                && (grant.Role == ResourceRole.Viewer || grant.Role == ResourceRole.Editor || grant.Role == ResourceRole.Owner)
            select new { user.Id, user.Email, user.FirstName, user.LastName, grant.Role, grant.ExpiresAt }).ToListAsync(ct);
        var combined = recipients.ToDictionary(r => r.RecipientId);
        foreach (var row in modern)
            combined[row.Id] = new(row.Id, row.Email, (row.FirstName + " " + row.LastName).Trim(),
                row.Role.ToString(), row.ExpiresAt?.UtcDateTime);
        return Result<List<FileShareRecipientDto>>.Success(combined.Values.OrderBy(r => r.Email).ToList());
    }
}
