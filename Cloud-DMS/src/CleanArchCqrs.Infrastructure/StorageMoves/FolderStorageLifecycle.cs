using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Infrastructure.StorageMoves;

/// <summary>On-demand partial-tree provisioning. Never scans cloud storage or verifies after mutations.</summary>
public sealed class FolderStorageLifecycle(AppDbContext db, IStorageServiceFactory factory,
    IServiceScopeFactory scopes, ICurrentUserService actor) : IFolderStorageLifecycle
{
    private sealed record ProvisionPlan(Guid ProviderId);

    public async Task StageAsync(Folder folder, DriveRef drive, CancellationToken ct)
    {
        var ownerKind = drive.Kind == DriveKind.Personal ? QuotaOwnerKind.User : QuotaOwnerKind.DepartmentShared;
        var eligible = await db.QuotaAllocations.IgnoreQueryFilters().Where(q => q.TenantId == drive.TenantId
            && q.OwnerKind == ownerKind && q.OwnerId == drive.OwnerId && q.GrantedBytes > 0)
            .Select(q => q.StorageProviderId).Distinct().ToListAsync(ct);
        if (eligible.Count == 0 && drive.DepartmentId.HasValue)
            eligible = await db.QuotaAllocations.IgnoreQueryFilters().Where(q => q.TenantId == drive.TenantId
                && q.OwnerKind == QuotaOwnerKind.Department && q.OwnerId == drive.DepartmentId && q.GrantedBytes > 0)
                .Select(q => q.StorageProviderId).Distinct().ToListAsync(ct);
        var available = await db.StorageProviders.IgnoreQueryFilters().Where(p => eligible.Contains(p.Id)
            && p.IsActive
            && (p.Type == StorageProviderType.GoogleDrive
                || p.Type == StorageProviderType.OneDrive
                || p.Type == StorageProviderType.S3))
            .Select(p => p.Id).OrderBy(id => id).ToListAsync(ct);
        if (available.Count == 0) throw new BusinessRuleException("FOLDER_STORAGE_PROVIDER_UNAVAILABLE");
        var parentNode = folder.ParentFolderId.HasValue ? StorageNode.ForFolder(folder.ParentFolderId.Value)
            : StorageNode.DriveRoot(drive.Kind, drive.OwnerId);
        var parentProviders = await db.ExternalFolders.IgnoreQueryFilters().Where(m => m.TenantId == drive.TenantId
            && m.NodeKind == parentNode.Kind && m.NodeId == parentNode.Id).Select(m => m.StorageProviderId).ToListAsync(ct);
        // Stable choice: prefer a parent representation, then sort eligible provider IDs. Recorded before remote I/O.
        var selected = available.FirstOrDefault(parentProviders.Contains);
        if (selected == Guid.Empty) selected = available[0];
        var op = new StorageMoveOperation { Kind = "ProvisionFolder", TenantId = drive.TenantId,
            ActorId = actor.UserId ?? throw new UnauthorizedAccessException(), ResourceId = folder.Id,
            IsFolder = true, DestinationId = folder.ParentFolderId, RequestKey = Guid.NewGuid().ToString("N"),
            StepsJson = JsonSerializer.Serialize(new ProvisionPlan(selected)), State = "Preparing" };
        folder.IsStoragePending = true;
        if (db.Entry(folder).State == EntityState.Detached) db.Folders.Add(folder);
        db.StorageMoveOperations.Add(op);
    }

    public async Task CreateAsync(Folder folder, DriveRef drive, CancellationToken ct)
    {
        await StageAsync(folder, drive, ct);
        var op = db.StorageMoveOperations.Local.Single(o => o.ResourceId == folder.Id && o.Kind == "ProvisionFolder" && o.State == "Preparing");
        await db.SaveChangesAsync(ct);
        try { await RecoverAsync(op.Id, ct); }
        catch
        {
            db.ChangeTracker.Clear();
            throw new StorageMoveException(op.Id, true);
        }
    }

    public async Task EnsureAsync(Guid folderId, CancellationToken ct, bool allowDeleted = false)
    {
        var folder = await db.Folders.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f => f.Id == folderId, ct)
            ?? throw new BusinessRuleException("FOLDER_NOT_FOUND");
        if (folder.IsDeleted && !allowDeleted) throw new BusinessRuleException("FOLDER_IN_TRASH");
        var mappings = await db.ExternalFolders.IgnoreQueryFilters().AsNoTracking().Where(m => m.TenantId == folder.TenantId
            && m.NodeKind == ExternalFolderNodeKind.Folder && m.NodeId == folder.Id).ToListAsync(ct);
        if (mappings.Count == 0)
        {
            var department = folder.DriveKind == DriveKind.DepartmentShared ? (Guid?)folder.DriveOwnerId
                : await db.Users.IgnoreQueryFilters().Where(u => u.Id == folder.DriveOwnerId).Select(u => u.DepartmentId).SingleAsync(ct);
            // Attach the existing row, never insert a second logical folder.
            var existing = await db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == folderId, ct);
            await CreateAsync(existing, new(folder.DriveKind, folder.DriveOwnerId, folder.TenantId, department), ct);
            return;
        }
        foreach (var mapping in mappings)
        {
            using var scope = scopes.CreateScope();
            var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == mapping.StorageProviderId, ct);
            await scope.ServiceProvider.GetRequiredService<IExternalFolderService>()
                .EnsureFolderAsync(provider, factory.CreateService(provider), StorageNode.ForFolder(folder.Id), ct);
        }
    }

    public async Task RecoverAsync(Guid operationId, CancellationToken ct)
    {
        var op = await db.StorageMoveOperations.IgnoreQueryFilters().SingleAsync(o => o.Id == operationId, ct);
        if (op.State == "Completed") return;
        if (op.Kind != "ProvisionFolder") throw new InvalidOperationException();
        var folder = await db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == op.ResourceId && f.TenantId == op.TenantId, ct);
        var plan = JsonSerializer.Deserialize<ProvisionPlan>(op.StepsJson) ?? throw new InvalidDataException();
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == plan.ProviderId, ct);
        if (!provider.IsActive) throw new BusinessRuleException("FOLDER_STORAGE_PROVIDER_UNAVAILABLE");
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IExternalFolderService>()
            .EnsureFolderAsync(provider, factory.CreateService(provider), StorageNode.ForFolder(folder.Id), ct);
        // Successful provider response is sufficient; no after-create inspection.
        folder.IsStoragePending = false; op.State = "Completed"; op.ErrorCode = null;
        await db.SaveChangesAsync(ct);
    }
}
