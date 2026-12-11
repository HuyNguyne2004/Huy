using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Infrastructure.StorageMoves;

/// <summary>Failure-only retry queue for existing handover relocations; never enumerates healthy resources.</summary>
public sealed class StoragePlacementRecovery(AppDbContext db, IStorageServiceFactory factory,
    IExternalFolderService external, ICurrentUserService current, IServiceScopeFactory scopes) : IStoragePlacementRecovery
{
    public async Task RelocateAsync(Guid resourceId, bool isFolder, CancellationToken ct)
    {
        // Lifecycle callers may still hold a completed transaction; isolate durable storage work.
        using var scope = scopes.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<StoragePlacementRecovery>();
        await service.RecordCoreAsync(resourceId, isFolder, ct);
        var op = await scope.ServiceProvider.GetRequiredService<AppDbContext>().StorageMoveOperations.IgnoreQueryFilters()
            .SingleAsync(o => o.ResourceId == resourceId && o.Kind == "AlignPlacement"
                && o.State != "Completed" && o.State != "RolledBack", ct);
        await service.RecoverAsync(op.Id, ct);
    }

    public async Task RecordAsync(Guid resourceId, bool isFolder, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<StoragePlacementRecovery>().RecordCoreAsync(resourceId, isFolder, ct);
    }

    private async Task RecordCoreAsync(Guid resourceId, bool isFolder, CancellationToken ct)
    {
        if (await db.StorageMoveOperations.IgnoreQueryFilters().AnyAsync(o => o.ResourceId == resourceId
            && o.State != "Completed" && o.State != "RolledBack", ct)) return;
        Guid tenant, owner;
        if (isFolder)
        {
            var folder = await db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == resourceId, ct);
            folder.IsStoragePending = true; tenant = folder.TenantId; owner = folder.OwnerId ?? folder.DriveOwnerId;
        }
        else
        {
            var file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == resourceId, ct);
            file.IsStoragePending = true; tenant = file.TenantId; owner = file.OwnerId;
        }
        db.StorageMoveOperations.Add(new StorageMoveOperation { Kind = "AlignPlacement", TenantId = tenant,
            ActorId = current.UserId ?? owner, ResourceId = resourceId, IsFolder = isFolder,
            RequestKey = Guid.NewGuid().ToString("N"), State = "RecoveryRequired", ErrorCode = "HANDOVER_STORAGE_PENDING" });
        await db.SaveChangesAsync(ct);
    }

    public async Task RecoverAsync(Guid id, CancellationToken ct)
    {
        var op = await db.StorageMoveOperations.IgnoreQueryFilters().SingleAsync(o => o.Id == id, ct);
        if (op.State == "Completed") return;
        if (op.IsFolder)
        {
            var folder = await db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == op.ResourceId, ct);
            var maps = await db.ExternalFolders.IgnoreQueryFilters().Where(m => m.TenantId == op.TenantId
                && m.NodeKind == CleanArchCqrs.Domain.Enums.ExternalFolderNodeKind.Folder && m.NodeId == folder.Id).ToListAsync(ct);
            if (maps.Count == 0)
            {
                // A legacy metadata-only empty folder has no object to relocate; create its first home.
                var kind = folder.DriveKind == DriveKind.Personal ? QuotaOwnerKind.User : QuotaOwnerKind.DepartmentShared;
                var providers = db.QuotaAllocations.IgnoreQueryFilters().Where(q => q.TenantId == op.TenantId
                    && q.GrantedBytes > 0 && (q.OwnerKind == kind && q.OwnerId == folder.DriveOwnerId
                        || q.OwnerKind == QuotaOwnerKind.Department && q.OwnerId == folder.DepartmentId))
                    .Select(q => q.StorageProviderId);
                var provider = await db.StorageProviders.IgnoreQueryFilters().Where(p => providers.Contains(p.Id)
                    && p.IsActive
                    && (p.Type == StorageProviderType.GoogleDrive
                        || p.Type == StorageProviderType.OneDrive
                        || p.Type == StorageProviderType.S3))
                    .OrderBy(p => p.Id).FirstOrDefaultAsync(ct) ?? throw new BusinessRuleException("FOLDER_STORAGE_PROVIDER_UNAVAILABLE");
                await external.EnsureFolderAsync(provider, factory.CreateService(provider), StorageNode.ForFolder(folder.Id), ct);
            }
            foreach (var map in maps)
                await Align(map.StorageProviderId, map.ExternalFolderId, folder.ParentFolderId,
                    StorageNode.DriveRoot(folder.DriveKind, folder.DriveOwnerId), ct);
            folder.IsStoragePending = false;
            db.Entry(folder).Property(f => f.IsStoragePending).IsModified = true;
        }
        else
        {
            var file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == op.ResourceId, ct);
            if (!file.StorageProviderId.HasValue) throw new BusinessRuleException("STORAGE_OBJECT_MAPPING_MISSING");
            var objects = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().Where(v => v.FileId == file.Id
                && v.TenantId == op.TenantId && v.PhysicalStorageDeletedAt == null && v.ProviderId.HasValue)
                .Select(v => new { Provider = v.ProviderId!.Value, Key = v.ObjectKey }).ToListAsync(ct);
            objects.Add(new { Provider = file.StorageProviderId.Value, Key = file.StorageKey });
            foreach (var obj in objects.Distinct())
                await Align(obj.Provider, obj.Key, file.FolderId, StorageNode.DriveRoot(file.DriveKind, file.DriveOwnerId), ct);
            file.IsStoragePending = false;
            db.Entry(file).Property(f => f.IsStoragePending).IsModified = true;
        }
        op.State = "Completed"; op.ErrorCode = null; await db.SaveChangesAsync(ct);
    }

    private async Task Align(Guid providerId, string objectId, Guid? folderId, StorageNode root, CancellationToken ct)
    {
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == providerId, ct);
        if (provider.Type == StorageProviderType.S3) return;
        var storage = factory.CreateService(provider);
        if (storage is not IStorageTreeOperations tree) throw new BusinessRuleException("PHYSICAL_MOVE_PROVIDER_UNSUPPORTED");
        var target = await external.EnsureFolderAsync(provider, storage,
            folderId.HasValue ? StorageNode.ForFolder(folderId.Value) : root, ct);
        var item = await tree.InspectTreeItemAsync(objectId, ct);
        if (item.ParentId != target) await tree.RelocateTreeItemAsync(objectId, target, item.Name, ct);
    }
}
