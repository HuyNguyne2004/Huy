using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Queries.StorageMoves;

public sealed record EnsureFolderStorageCommand(Guid Id) : IRequest;
public sealed class EnsureFolderStorageHandler(IApplicationDbContext db, IFileAccessContextResolver resolver,
    IDriveAccessService access, IFolderStorageLifecycle storage) : IRequestHandler<EnsureFolderStorageCommand>
{
    public async Task Handle(EnsureFolderStorageCommand request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        var folder = await db.Folders.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f => f.Id == request.Id
            && f.TenantId == context.TenantId && !f.IsDeleted, ct) ?? throw new KeyNotFoundException();
        await access.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, ct);
        await storage.EnsureAsync(folder.Id, ct);
    }
}

public sealed record FolderStorageGap(Guid Id, string Name, bool Pending);
public sealed record GetFolderStorageGapsQuery : IRequest<IReadOnlyList<FolderStorageGap>>, ISensitiveReadRequest;
public sealed class GetFolderStorageGapsHandler(IApplicationDbContext db, IFileAccessContextResolver resolver)
    : IRequestHandler<GetFolderStorageGapsQuery, IReadOnlyList<FolderStorageGap>>
{
    public async Task<IReadOnlyList<FolderStorageGap>> Handle(GetFolderStorageGapsQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        // Manual metadata-only report: no Google Drive listing or remote reconciliation.
        return await db.Folders.IgnoreQueryFilters().AsNoTracking().Where(f => f.TenantId == context.TenantId
            && f.DriveOwnerId == context.Actor.UserId && f.DriveKind == CleanArchCqrs.Domain.Enums.DriveKind.Personal && !f.IsDeleted
            && (f.IsStoragePending || !db.ExternalFolders.IgnoreQueryFilters().Any(m => m.NodeKind == CleanArchCqrs.Domain.Enums.ExternalFolderNodeKind.Folder
                && m.NodeId == f.Id && m.TenantId == context.TenantId)))
            .OrderBy(f => f.Id).Take(100).Select(f => new FolderStorageGap(f.Id, f.Name, f.IsStoragePending)).ToListAsync(ct);
    }
}

public sealed record EnsureDriveFolderStorageCommand(CleanArchCqrs.Domain.Enums.DriveKind Drive, Guid? DepartmentId,
    int Page = 1) : IRequest<int>;
public sealed class EnsureDriveFolderStorageHandler(IApplicationDbContext db, IDriveAccessService access,
    IFolderStorageLifecycle storage) : IRequestHandler<EnsureDriveFolderStorageCommand, int>
{
    public async Task<int> Handle(EnsureDriveFolderStorageCommand request, CancellationToken ct)
    {
        if (request.Page is < 1 or > 10000) throw new ArgumentException("Invalid page.");
        var drive = await access.ResolveAsync(request.Drive, request.DepartmentId, ct);
        var ids = await db.Folders.IgnoreQueryFilters().AsNoTracking().Where(f => f.TenantId == drive.TenantId
            && f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId && !f.IsDeleted)
            .OrderBy(f => f.Id).Skip((request.Page - 1) * 100).Take(100).Select(f => f.Id).ToListAsync(ct);
        foreach (var id in ids) await storage.EnsureAsync(id, ct);
        return ids.Count;
    }
}
