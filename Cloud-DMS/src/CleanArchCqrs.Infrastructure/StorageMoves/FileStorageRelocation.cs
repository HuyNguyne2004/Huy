using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Infrastructure.StorageMoves;

public sealed class FileStorageRelocation(IServiceScopeFactory scopes, IStorageServiceFactory factory) : IFileStorageRelocation
{
    public async Task<StorageMoveOperation> PrepareRootRestoreAsync(FileEntry file, Guid actorId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var external = scope.ServiceProvider.GetRequiredService<IExternalFolderService>();
        var versions = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().Where(v => v.FileId == file.Id
            && v.TenantId == file.TenantId && v.PhysicalStorageDeletedAt == null && v.ProviderId.HasValue)
            .Select(v => new { Provider = v.ProviderId!.Value, Key = v.ObjectKey }).ToListAsync(ct);
        if (!file.StorageProviderId.HasValue) throw new BusinessRuleException("STORAGE_OBJECT_MAPPING_MISSING");
        versions.Add(new { Provider = file.StorageProviderId.Value, Key = file.StorageKey });
        var steps = new List<StorageMoveStep>();
        foreach (var obj in versions.Distinct())
        {
            var provider = await db.StorageProviders.IgnoreQueryFilters().SingleAsync(p => p.Id == obj.Provider, ct);
            if (provider.Type == CleanArchCqrs.Domain.Entities.StorageProviderType.S3) continue;
            var storage = factory.CreateService(provider);
            if (storage is not IStorageTreeOperations tree) throw new BusinessRuleException("PHYSICAL_MOVE_PROVIDER_UNSUPPORTED");
            var target = await external.EnsureFolderAsync(provider, storage, StorageNode.DriveRoot(file.DriveKind, file.DriveOwnerId), ct);
            var item = await tree.InspectTreeItemAsync(obj.Key, ct);
            if (item.IsFolder || item.ParentId is null) throw new BusinessRuleException("STORAGE_OBJECT_KIND_MISMATCH");
            if (item.ParentId != target) steps.Add(new(provider.Id, item.Id, item.ParentId, target, item.Name, item.Name));
        }
        var op = new StorageMoveOperation { TenantId = file.TenantId, ActorId = actorId, ResourceId = file.Id,
            RequestKey = Guid.NewGuid().ToString("N"), State = "Moving", StepsJson = JsonSerializer.Serialize(steps) };
        db.StorageMoveOperations.Add(op); await db.SaveChangesAsync(ct);
        try
        {
            foreach (var step in steps)
            {
                var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == step.ProviderId, ct);
                await ((IStorageTreeOperations)factory.CreateService(provider)).RelocateTreeItemAsync(step.ObjectId, step.NewParent, step.NewName, ct);
            }
            db.Entry(op).State = EntityState.Detached;
            return op;
        }
        catch { throw new StorageMoveException(op.Id, true); }
    }
}
