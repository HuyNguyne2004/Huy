using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.StorageMoves;

public sealed record StorageMoveStep(Guid ProviderId, string ObjectId, string OldParent, string NewParent,
    string OldName, string NewName);

/// <summary>Physical-first saga; HTTP/worker entry points hold the global storage writer fence.</summary>
public sealed class PhysicalFirstMoveService(AppDbContext db, IStorageServiceFactory factory,
    IServiceScopeFactory scopes, ICurrentUserService current, ILogger<PhysicalFirstMoveService> logger,
    IFileAccessContextResolver security, IAccessSnapshotStore snapshots)
    : IPhysicalFirstMoveService
{
    public async Task ExecuteAsync(PhysicalMoveIntent intent, Func<CancellationToken, Task> stageMapping, CancellationToken ct)
    {
        var actor = current.UserId ?? throw new UnauthorizedAccessException();
        var context = await security.ResolveContextAsync(ct);
        if (context.Actor.UserId != actor || context.TenantId != intent.Drive.TenantId)
            throw new UnauthorizedAccessException();
        var beforeSecurity = await snapshots.ReadAsync(context.Actor, new("none", null), ct);
        ValidateSecurity(beforeSecurity, context);
        var key = intent.RequestKey ?? Guid.NewGuid().ToString("N");
        if (key.Length is < 1 or > 128) throw new BusinessRuleException("INVALID_MOVE_KEY");
        var prior = await db.StorageMoveOperations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(o =>
            o.TenantId == intent.Drive.TenantId && o.ActorId == actor && o.RequestKey == key, ct);
        if (prior is not null)
        {
            if (prior.ResourceId != intent.ResourceId || prior.IsFolder != intent.IsFolder || prior.DestinationId != intent.DestinationId)
                throw new BusinessRuleException("MOVE_KEY_CONFLICT");
            if (prior.State == "Completed")
            {
                var stillAtDestination = intent.IsFolder
                    ? await db.Folders.IgnoreQueryFilters().AnyAsync(f => f.Id == intent.ResourceId && !f.IsDeleted
                        && f.TenantId == intent.Drive.TenantId && f.ParentFolderId == intent.DestinationId, ct)
                    : await db.FileEntries.IgnoreQueryFilters().AnyAsync(f => f.Id == intent.ResourceId && !f.IsDeleted
                        && f.TenantId == intent.Drive.TenantId && f.FolderId == intent.DestinationId, ct);
                if (!stillAtDestination) throw new BusinessRuleException("MOVE_RESULT_SUPERSEDED");
                return;
            }
            throw new BusinessRuleException($"MOVE_NOT_COMPLETED:{prior.Id:D}");
        }
        if (await db.StorageMoveOperations.IgnoreQueryFilters().AnyAsync(o => o.State != "Completed" && o.State != "RolledBack", ct))
            throw new BusinessRuleException("STORAGE_MOVE_RECOVERY_REQUIRED");
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Move must start before staging changes.");
        var op = new StorageMoveOperation { TenantId = intent.Drive.TenantId, ActorId = actor,
            ResourceId = intent.ResourceId, IsFolder = intent.IsFolder, DestinationId = intent.DestinationId, RequestKey = key };
        db.StorageMoveOperations.Add(op); await db.SaveChangesAsync(ct);
        try
        {
            var steps = await PlanAsync(intent, true, ct);
            op.StepsJson = JsonSerializer.Serialize(steps); op.State = "Moving";
            await db.SaveChangesAsync(ct); // Write-ahead: every step is recorded before any relocation.
            foreach (var step in steps) await ApplyAsync(step, false, ct);
            ct.ThrowIfCancellationRequested();
            var after = await security.ResolveContextAsync(ct);
            if (after != context) throw new AuthorizationChangedException();
            var afterSecurity = await snapshots.ReadAsync(context.Actor, new("none", null), ct);
            ValidateSecurity(afterSecurity, context);
            if (!afterSecurity.SnapshotsComplete || afterSecurity.Scopes.Count == 0
                || afterSecurity.Scopes.Any(s => s.IsUpdating || !s.Complete)
                || beforeSecurity.Generation != afterSecurity.Generation
                || beforeSecurity.User?.Version != afterSecurity.User?.Version
                || beforeSecurity.Session?.Version != afterSecurity.Session?.Version
                || beforeSecurity.Identity?.Version != afterSecurity.Identity?.Version
                || !beforeSecurity.Scopes.OrderBy(s => s.Key).SequenceEqual(afterSecurity.Scopes.OrderBy(s => s.Key)))
                throw new AuthorizationChangedException();
            await stageMapping(ct); // Rechecks authority/version; no SaveChanges inside this callback.
            op.State = "Completed"; op.ErrorCode = null;
            await db.SaveChangesAsync(ct); // Logical placement, outbox and Completed are one transaction.
        }
        catch (Exception error)
        {
            // A lost commit acknowledgement must not undo a move that SQL committed successfully.
            db.ChangeTracker.Clear();
            // If the request/fence is cancelled, leave the journal for the exclusively fenced recovery worker.
            if (ct.IsCancellationRequested)
                throw new StorageMoveException(op.Id, true);
            using var recoveryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                using var scope = scopes.CreateScope();
                var recovery = scope.ServiceProvider.GetRequiredService<PhysicalFirstMoveService>();
                var state = await recovery.dbStateAsync(op.Id, recoveryDeadline.Token);
                if (state == "Completed") return;
                await recovery.RecoverAsync(op.Id, recoveryDeadline.Token,
                    error is BusinessRuleException business ? business.Message : "STORAGE_MOVE_FAILED");
            }
            catch
            {
                logger.LogWarning("Storage move {OperationId} requires recovery; writer fence remains active.", op.Id);
                throw new StorageMoveException(op.Id, true);
            }
            logger.LogWarning("Storage move {OperationId} rolled back ({ErrorType}).", op.Id, error.GetType().Name);
            throw new StorageMoveException(op.Id, false);
        }
    }

    private Task<string> dbStateAsync(Guid id, CancellationToken ct) => db.StorageMoveOperations.IgnoreQueryFilters()
        .Where(o => o.Id == id).Select(o => o.State).SingleAsync(ct);

    private static void ValidateSecurity(AccessEvaluationInput input, CleanArchCqrs.Application.Common.Models.Files.FileAccessContext context)
    {
        if (!input.SnapshotsComplete || string.IsNullOrEmpty(input.Generation) || input.Scopes.Count == 0
            || input.Scopes.Any(s => !s.Complete || s.IsUpdating) || input.Identity is not { Ready: true })
            throw new SecurityUnavailableException();
        if (input.User is not { IsActive: true } || input.User.UserId != context.Actor.UserId
            || input.User.TenantId != context.TenantId || input.Identity.Active != true
            || input.Session is not { IsActive: true, Complete: true } || input.Session.UserId != context.Actor.UserId
            || input.Session.SessionId != context.Actor.SessionId || input.Session.ExpiresAt <= input.ServerTime)
            throw new AuthorizationChangedException();
    }

    public async Task<StorageMoveReport> ReportAsync(PhysicalMoveIntent intent, CancellationToken ct)
    {
        try { return new(true, null, (await PlanAsync(intent, false, ct)).Count); }
        catch (BusinessRuleException e) { return new(false, e.Message, 0); }
    }

    private async Task<List<StorageMoveStep>> PlanAsync(PhysicalMoveIntent intent, bool provision, CancellationToken ct)
    {
        var tenant = intent.Drive.TenantId;
        // Previously issued direct-upload URLs can still write outside the HTTP writer fence.
        // Drain their sessions before moving a physical subtree.
        if (await db.FileUploadSessions.IgnoreQueryFilters().AnyAsync(s => s.TenantId == tenant
            && (s.Status == FileUploadStatus.Pending || s.Status == FileUploadStatus.Completing || s.Status == FileUploadStatus.Uploaded
                || s.Status != FileUploadStatus.Completed && s.StorageCleanedAt == null), ct)
            || await db.LegacyUploadIntents.IgnoreQueryFilters().AnyAsync(s => s.TenantId == tenant
                && s.Status != "Committed" && s.StorageCleanedAt == null, ct))
            throw new BusinessRuleException("MOVE_ACTIVE_UPLOADS_MUST_DRAIN");
        var folders = await db.Folders.IgnoreQueryFilters().AsNoTracking().Where(f => f.TenantId == tenant).ToListAsync(ct);
        void ValidatePath(Guid? folderId)
        {
            var seen = new HashSet<Guid>();
            while (folderId.HasValue)
            {
                var f = folders.SingleOrDefault(f => f.Id == folderId);
                if (!seen.Add(folderId.Value) || seen.Count > 128) throw new BusinessRuleException("STORAGE_TREE_CYCLE");
                if (f is null || f.DriveKind != intent.Drive.Kind || f.DriveOwnerId != intent.Drive.OwnerId)
                    throw new BusinessRuleException("STORAGE_TREE_OWNERSHIP_MISMATCH");
                folderId = f.ParentFolderId;
            }
        }
        ValidatePath(intent.DestinationId);
        if (intent.IsFolder) ValidatePath(intent.ResourceId);
        var ids = new HashSet<Guid>();
        var orderedFolders = new List<Folder>();
        if (intent.IsFolder)
        {
            if (intent.ResourceId == intent.Drive.OwnerId || intent.ResourceId == tenant
                || intent.ResourceId == intent.Drive.DepartmentId
                || await db.ExternalFolders.IgnoreQueryFilters().AnyAsync(e => e.TenantId == tenant
                    && e.NodeId == intent.ResourceId && e.NodeKind != ExternalFolderNodeKind.Folder, ct))
                throw new BusinessRuleException("STORAGE_ROOT_MOVE_FORBIDDEN");
            var root = folders.SingleOrDefault(f => f.Id == intent.ResourceId)
                ?? throw new BusinessRuleException("MOVE_SOURCE_MISSING");
            if (root.IsDeleted && !intent.AllowDeleted || root.AuthorizationVersion != intent.SourceVersion)
                throw new BusinessRuleException("MOVE_SOURCE_CHANGED");
            ids.Add(root.Id); orderedFolders.Add(root);
            for (var i = 0; i < orderedFolders.Count; i++)
            {
                foreach (var child in folders.Where(f => f.ParentFolderId == orderedFolders[i].Id))
                {
                    if (!ids.Add(child.Id)) throw new BusinessRuleException("STORAGE_TREE_CYCLE");
                    orderedFolders.Add(child);
                }
                if (orderedFolders.Count > 10000) throw new BusinessRuleException("STORAGE_TREE_LIMIT_EXCEEDED");
            }
            if (intent.DestinationId.HasValue && ids.Contains(intent.DestinationId.Value))
                throw new BusinessRuleException("STORAGE_TREE_CYCLE");
        }
        var files = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().Where(f => f.TenantId == tenant
            && f.Lifecycle != FileLifecycle.Purged && (intent.IsFolder ? f.FolderId.HasValue && ids.Contains(f.FolderId.Value)
                : f.Id == intent.ResourceId)).ToListAsync(ct);
        if (!intent.IsFolder && files.Count != 1) throw new BusinessRuleException("MOVE_SOURCE_MISSING");
        if (!intent.IsFolder && (files[0].IsDeleted || files[0].Lifecycle != FileLifecycle.Active
            || files[0].AuthorizationVersion != intent.SourceVersion))
            throw new BusinessRuleException("MOVE_SOURCE_CHANGED");
        if (!intent.IsFolder) ValidatePath(files[0].FolderId);
        if (files.Any(f => f.DriveKind != intent.Drive.Kind || f.DriveOwnerId != intent.Drive.OwnerId)
            || orderedFolders.Any(f => f.DriveKind != intent.Drive.Kind || f.DriveOwnerId != intent.Drive.OwnerId))
            throw new BusinessRuleException("STORAGE_TREE_OWNERSHIP_MISMATCH");
        if (intent.DestinationId.HasValue && !folders.Any(f => f.Id == intent.DestinationId && !f.IsDeleted
            && f.DriveKind == intent.Drive.Kind && f.DriveOwnerId == intent.Drive.OwnerId))
            throw new BusinessRuleException("MOVE_DESTINATION_MISSING");
        var fileIds = files.Select(f => f.Id).ToArray();
        var versions = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.TenantId == tenant && fileIds.Contains(v.FileId) && v.PhysicalStorageDeletedAt == null).ToListAsync(ct);
        var references = files.Where(f => f.StorageProviderId.HasValue && !string.IsNullOrEmpty(f.StorageKey))
            .Select(f => (Provider: f.StorageProviderId!.Value, Key: f.StorageKey, File: f))
            .Concat(versions.Where(v => v.ProviderId.HasValue).Select(v => (Provider: v.ProviderId!.Value, Key: v.ObjectKey, File: files.Single(f => f.Id == v.FileId))))
            .ToList();
        if (references.GroupBy(x => (x.Provider, x.Key)).Any(g => g.Select(x => x.File.Id).Distinct().Count() > 1))
            throw new BusinessRuleException("STORAGE_OBJECT_SHARED_MAPPING");
        var objects = references.DistinctBy(x => (x.Provider, x.Key)).ToList();
        if (files.Any(f => !objects.Any(o => o.File.Id == f.Id)))
            throw new BusinessRuleException("STORAGE_OBJECT_MAPPING_MISSING");
        if (versions.Any(v => string.IsNullOrWhiteSpace(v.ObjectKey)))
            throw new BusinessRuleException("STORAGE_OBJECT_MAPPING_MISSING");
        var mappings = await db.ExternalFolders.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.TenantId == tenant && e.NodeKind == ExternalFolderNodeKind.Folder && ids.Contains(e.NodeId)).ToListAsync(ct);
        var providerIds = objects.Select(o => o.Provider).Concat(mappings.Select(m => m.StorageProviderId)).Distinct().ToArray();
        if (intent.IsFolder && providerIds.Length == 0) throw new BusinessRuleException("STORAGE_MAPPING_MISSING");
        if (providerIds.Length > 100 || objects.Count + mappings.Count > 10000)
            throw new BusinessRuleException("STORAGE_TREE_LIMIT_EXCEEDED");
        var steps = new List<StorageMoveStep>();
        foreach (var providerId in providerIds)
        {
            var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct)
                ?? throw new BusinessRuleException("STORAGE_PROVIDER_MISSING");
            if (provider.Type == StorageProviderType.S3)
                continue;
            if (provider.Type is not (StorageProviderType.GoogleDrive or StorageProviderType.OneDrive)
                || factory.CreateService(provider) is not IStorageTreeOperations storage)
                throw new BusinessRuleException("PHYSICAL_MOVE_PROVIDER_UNSUPPORTED");
            // Provision using a separate context: EnsureFolderAsync saves mappings immediately.
            using var scope = scopes.CreateScope();
            var external = scope.ServiceProvider.GetRequiredService<IExternalFolderService>();
            var providerStorage = factory.CreateService(provider);
            async Task<string> Resolve(StorageNode node)
            {
                if (provision) return await external.EnsureFolderAsync(provider, providerStorage, node, ct);
                return await external.FindAsync(providerId, node, ct) ?? throw new BusinessRuleException("STORAGE_MAPPING_MISSING");
            }
            // Materialize only branches containing this provider's objects or existing folder homes.
            var required = mappings.Where(m => m.StorageProviderId == providerId).Select(m => m.NodeId).ToHashSet();
            foreach (var obj in objects.Where(o => o.Provider == providerId))
                if (obj.File.FolderId.HasValue && ids.Contains(obj.File.FolderId.Value)) required.Add(obj.File.FolderId.Value);
            foreach (var id in required.ToArray())
            {
                var cursor = orderedFolders.Single(f => f.Id == id).ParentFolderId;
                while (cursor.HasValue && ids.Contains(cursor.Value) && required.Add(cursor.Value))
                    cursor = orderedFolders.Single(f => f.Id == cursor.Value).ParentFolderId;
            }
            var providerFolders = orderedFolders.Where(f => required.Contains(f.Id)).ToList();
            var physical = new Dictionary<Guid, string>();
            foreach (var folder in providerFolders)
            {
                // Include paths to all objects, even if an old metadata-only move left them elsewhere.
                physical[folder.Id] = await Resolve(StorageNode.ForFolder(folder.Id));
            }
            if (physical.Values.Distinct().Count() != physical.Count)
                throw new BusinessRuleException("STORAGE_FOLDER_SHARED_MAPPING");
            var target = await Resolve(intent.DestinationId.HasValue ? StorageNode.ForFolder(intent.DestinationId.Value)
                : StorageNode.DriveRoot(intent.Drive.Kind, intent.Drive.OwnerId));
            var driveRoot = await Resolve(StorageNode.DriveRoot(intent.Drive.Kind, intent.Drive.OwnerId));
            async Task AssertUnderRoot(string id, string? forbidden = null)
            {
                var seen = new HashSet<string>();
                string? cursor = id;
                while (cursor is not null && seen.Count < 128 && seen.Add(cursor))
                {
                    if (cursor == forbidden) throw new BusinessRuleException("STORAGE_TREE_CYCLE");
                    if (cursor == driveRoot) return;
                    cursor = (await storage.InspectTreeItemAsync(cursor, ct)).ParentId;
                }
                throw new BusinessRuleException("STORAGE_TREE_OUTSIDE_DRIVE_ROOT");
            }
            await AssertUnderRoot(target, intent.IsFolder ? physical[intent.ResourceId] : null);
            var expected = physical.Values.Concat(objects.Where(o => o.Provider == providerId).Select(o => o.Key)).ToHashSet();
            foreach (var folderId in physical.Values)
            {
                await AssertUnderRoot(folderId);
                if (await db.ExternalFolders.IgnoreQueryFilters().AnyAsync(e => e.StorageProviderId == providerId
                    && e.ExternalFolderId == folderId && (e.NodeKind != ExternalFolderNodeKind.Folder || !ids.Contains(e.NodeId)), ct))
                    throw new BusinessRuleException("STORAGE_FOLDER_SHARED_MAPPING");
                var children = await storage.ListTreeChildrenAsync(folderId, ct);
                if (children.Any(c => !expected.Contains(c.Id)))
                    throw new BusinessRuleException("STORAGE_TREE_DRIFT_UNEXPECTED_CHILD");
            }
            // Align objects and nested folders before moving the root container.
            foreach (var obj in objects.Where(o => o.Provider == providerId))
            {
                // Shared object IDs cannot be moved independently without changing another resource's location.
                if (await db.FileEntries.IgnoreQueryFilters().AnyAsync(f => f.StorageProviderId == providerId
                    && f.StorageKey == obj.Key && f.Id != obj.File.Id, ct)
                    || await db.FileContentVersions.IgnoreQueryFilters().AnyAsync(v => v.ProviderId == providerId
                        && v.ObjectKey == obj.Key && v.FileId != obj.File.Id && v.PhysicalStorageDeletedAt == null, ct))
                    throw new BusinessRuleException("STORAGE_OBJECT_SHARED_MAPPING");
                var destination = intent.IsFolder ? physical[obj.File.FolderId!.Value] : target;
                await AssertUnderRoot(obj.Key);
                var item = await storage.InspectTreeItemAsync(obj.Key, ct);
                if (item.IsFolder) throw new BusinessRuleException("STORAGE_OBJECT_KIND_MISMATCH");
                Add(item, destination, item.Name);
            }
            foreach (var folder in providerFolders.AsEnumerable().Reverse())
            {
                var item = await storage.InspectTreeItemAsync(physical[folder.Id], ct);
                if (!item.IsFolder) throw new BusinessRuleException("STORAGE_OBJECT_KIND_MISMATCH");
                var destination = folder.Id == intent.ResourceId ? target : physical[folder.ParentFolderId!.Value];
                Add(item, destination, folder.Id == intent.ResourceId ? intent.Name : folder.Name);
            }
            void Add(StorageTreeItem item, string parent, string name)
            {
                if (item.ParentId is null) throw new BusinessRuleException("STORAGE_ROOT_MOVE_FORBIDDEN");
                if (item.Id == parent) throw new BusinessRuleException("STORAGE_TREE_CYCLE");
                if (item.ParentId != parent || item.Name != name)
                    steps.Add(new(providerId, item.Id, item.ParentId, parent, item.Name, name));
            }
        }
        return steps;
    }

    private async Task ApplyAsync(StorageMoveStep step, bool rollback, CancellationToken ct)
    {
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == step.ProviderId, ct);
        if (factory.CreateService(provider) is not IStorageTreeOperations storage)
            throw new BusinessRuleException("PHYSICAL_MOVE_PROVIDER_UNSUPPORTED");
        var item = await storage.InspectTreeItemAsync(step.ObjectId, ct);
        var parent = rollback ? step.OldParent : step.NewParent;
        var name = rollback ? step.OldName : step.NewName;
        if (item.ParentId == parent && item.Name == name) return;
        if (item.ParentId != step.OldParent && item.ParentId != step.NewParent
            || item.Name != step.OldName && item.Name != step.NewName)
            throw new BusinessRuleException("STORAGE_MOVE_REMOTE_CONFLICT");
        await storage.RelocateTreeItemAsync(step.ObjectId, parent, name, ct);
    }

    public async Task RecoverAsync(Guid id, CancellationToken ct, string? cause = null)
    {
        var op = await db.StorageMoveOperations.IgnoreQueryFilters().SingleAsync(o => o.Id == id, ct);
        if (op.State is "Completed" or "RolledBack") return;
        op.State = "Recovering"; op.ErrorCode = cause ?? op.ErrorCode; await db.SaveChangesAsync(ct);
        try
        {
            var steps = JsonSerializer.Deserialize<List<StorageMoveStep>>(op.StepsJson) ?? throw new InvalidDataException();
            foreach (var step in steps.AsEnumerable().Reverse()) await ApplyAsync(step, true, ct);
            op.State = "RolledBack"; op.ErrorCode ??= "MOVE_ABORTED";
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            op.State = "RecoveryRequired"; op.ErrorCode = "STORAGE_MOVE_RECOVERY_REQUIRED";
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await db.SaveChangesAsync(deadline.Token);
            throw;
        }
    }
}
