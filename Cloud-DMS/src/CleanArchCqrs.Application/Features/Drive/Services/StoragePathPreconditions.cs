using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Drive.Services;

public static class StoragePathPreconditions
{
    public static async Task CheckFileAsync(IApplicationDbContext db, IStorageServiceFactory factory, FileEntry file, CancellationToken ct)
    {
        if (!file.StorageProviderId.HasValue) throw new BusinessRuleException("STORAGE_OBJECT_MAPPING_MISSING");
        var provider = await db.StorageProviders.FindAsync([file.StorageProviderId.Value], ct)
            ?? throw new BusinessRuleException("STORAGE_PROVIDER_MISSING");
        var storage = factory.CreateService(provider);
        if (storage is not IStorageTreeOperations tree) return;
        var parent = await new ExternalFolderService(db).EnsureFolderAsync(provider, storage,
            file.FolderId.HasValue ? StorageNode.ForFolder(file.FolderId.Value) : StorageNode.DriveRoot(file.DriveKind, file.DriveOwnerId), ct);
        var item = await tree.InspectTreeItemAsync(file.StorageKey, ct);
        if (item.IsFolder || item.ParentId != parent) throw new BusinessRuleException("STORAGE_PATH_MISMATCH");
    }
}
