using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Queries.StorageMoves;

public sealed record StorageMoveStatus(Guid Id, Guid ResourceId, bool IsFolder, Guid? DestinationId,
    string State, string? ErrorCode, DateTime CreatedAt);
public sealed record GetStorageMovesQuery(Guid? Id = null) : IRequest<IReadOnlyList<StorageMoveStatus>>, ISensitiveReadRequest;
public sealed class GetStorageMovesHandler(IApplicationDbContext db, IFileAccessContextResolver resolver)
    : IRequestHandler<GetStorageMovesQuery, IReadOnlyList<StorageMoveStatus>>
{
    public async Task<IReadOnlyList<StorageMoveStatus>> Handle(GetStorageMovesQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        return await db.StorageMoveOperations.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.TenantId == context.TenantId && o.ActorId == context.Actor.UserId && (!request.Id.HasValue || o.Id == request.Id))
            .OrderByDescending(o => o.CreatedAt).Take(50)
            .Select(o => new StorageMoveStatus(o.Id, o.ResourceId, o.IsFolder, o.DestinationId, o.State, o.ErrorCode, o.CreatedAt)).ToListAsync(ct);
    }
}

public sealed record GetStorageMoveReportQuery(Guid ResourceId, bool IsFolder, Guid? DestinationId)
    : IRequest<StorageMoveReport>, ISensitiveReadRequest;
public sealed class GetStorageMoveReportHandler(IApplicationDbContext db, IDriveAccessService access,
    IFileAccessContextResolver resolver, IPhysicalFirstMoveService moves) : IRequestHandler<GetStorageMoveReportQuery, StorageMoveReport>
{
    public async Task<StorageMoveReport> Handle(GetStorageMoveReportQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        if (request.IsFolder)
        {
            var folder = await db.Folders.AsNoTracking().SingleOrDefaultAsync(f => f.Id == request.ResourceId
                && f.TenantId == context.TenantId && !f.IsDeleted, ct);
            if (folder is null) return new(false, "MOVE_SOURCE_MISSING", 0);
            var drive = await access.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, ct);
            return await moves.ReportAsync(new(true, folder.Id, request.DestinationId, drive, folder.AuthorizationVersion, folder.Name), ct);
        }
        var file = await db.FileEntries.AsNoTracking().SingleOrDefaultAsync(f => f.Id == request.ResourceId
            && f.TenantId == context.TenantId && !f.IsDeleted, ct);
        if (file is null) return new(false, "MOVE_SOURCE_MISSING", 0);
        var fileDrive = await access.EnsureCanManageAsync(file.DriveKind, file.DriveOwnerId, ct);
        return await moves.ReportAsync(new(false, file.Id, request.DestinationId, fileDrive, file.AuthorizationVersion, file.Name), ct);
    }
}
