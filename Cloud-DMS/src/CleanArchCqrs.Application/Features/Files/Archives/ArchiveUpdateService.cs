using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Application.Features.Files.Archives;

public sealed class ArchiveUpdateConflictException() : Exception("Package changed; refresh and try again.");
public sealed record ArchiveUploadContext(long DocumentVersion, bool CanUpload, long MaxBytes);
public sealed record ArchiveUpdateStatus(Guid Id, string Status, string? FailureCode, long? DocumentVersion);

public sealed class ArchiveUpdateService(IApplicationDbContext db, IFileAccessService access,
    IAccessSnapshotStore snapshots, AccessPolicyEvaluator evaluator, IStorageServiceFactory storageFactory,
    IZipPackageUpdater updater, IVirusScannerService scanner, UploadQuota quota,
    IExternalFolderService folders, IQuotaPlacementService placement, IOptions<LargeUploadOptions> options, IArchiveStagingLease stagingLease)
{
    private long MaxBytes => options.Value.Upload.MaxStorageBytes;
    private long StagingLimit => options.Value.Upload.MaxStagingBytesPerProvider;
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static ArchiveUpdateStatus ToStatus(ArchiveUpdateOperation operation) =>
        new(operation.Id, operation.Status, operation.FailureCode, operation.PublishedVersion);

    public async Task<ArchiveUploadContext> ContextAsync(FileAccessContext context, Guid id, CancellationToken ct)
    {
        var file = await FileAsync(context, id, ct);
        var read = await access.CheckAsync(context, id, PermissionNames.FileRead, ct);
        if (read is null) throw new AuthorizationChangedException();
        if (read.DocumentVersion != file.DocumentVersion) throw new ArchiveUpdateConflictException();
        return new(file.DocumentVersion, await CanWriteAsync(context, file, ct), MaxBytes);
    }

    private async Task<FileEntry> FileAsync(FileAccessContext context, Guid id, CancellationToken ct) =>
        await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f => f.Id == id && f.TenantId == context.TenantId
            && !f.IsDeleted && f.Lifecycle == FileLifecycle.Active, ct) ?? throw new AuthorizationChangedException();

    private async Task<bool> CanWriteAsync(FileAccessContext context, FileEntry file, CancellationToken ct)
    {
        if (file.ArchiveKind is not ("folder" or "batch") || file.IsStoragePending || file.ScanStatus != "Clean"
            || file.StorageProviderId is null || file.QuotaAllocationId is null) return false;
        if (!await db.StorageProviders.IgnoreQueryFilters().AnyAsync(p => p.Id == file.StorageProviderId && p.IsActive, ct)) return false;
        var content = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(v =>
            v.FileId == file.Id && v.TenantId == context.TenantId && v.DocumentVersion == file.DocumentVersion, ct);
        if (content is null || content.MinioObjectKey is not null || content.ProviderId != file.StorageProviderId
            || content.ObjectKey != file.StorageKey || content.PhysicalStorageDeletedAt is not null) return false;
        // An ordinary single ZIP can have one distribution record. Do not charge the
        // primary allocation for bytes that belong to other chunks/providers.
        var chunks = await db.FileChunks.AsNoTracking().Where(c => c.FileContentVersionId == content.Id).ToArrayAsync(ct);
        if (chunks.Length > 1 || chunks.Any(c => c.StorageProviderId != file.StorageProviderId
            || c.AllocationId != file.QuotaAllocationId || c.ObjectKey != file.StorageKey || c.SizeBytes != file.SizeBytes
            || c.Status != ChunkStatus.OnDrive)) return false;
        var ownsDrive = file.DriveKind == DriveKind.Personal
            ? file.OwnerId == context.Actor.UserId && file.DriveOwnerId == context.Actor.UserId
            : await FileSharingPolicy.CanManageFileAsync(db, context, file, ct);
        if (!ownsDrive) return false;
        var write = await access.CheckAsync(context, file.Id, PermissionNames.FileUpdate, ct);
        if (write is null) return false;
        if (write.DocumentVersion != file.DocumentVersion) throw new ArchiveUpdateConflictException();
        var input = await snapshots.ReadAsync(context.Actor, new("tenant", context.TenantId), ct);
        var decision = evaluator.Evaluate(input with { Resource = new(context.TenantId, context.TenantId,
            null, Guid.Empty, FileLifecycle.Active, 0) }, PermissionNames.FileUpload).Decision;
        if (decision == AuthorizationDecision.Unavailable) throw new SecurityUnavailableException();
        return decision == AuthorizationDecision.Allow;
    }

    private async Task<FileEntry> RequireAsync(FileAccessContext context, Guid id, long version, CancellationToken ct)
    {
        var file = await FileAsync(context, id, ct);
        if (!await CanWriteAsync(context, file, ct)
            || await access.CheckAsync(context, id, PermissionNames.FileRead, ct) is null) throw new AuthorizationChangedException();
        if (file.DocumentVersion != version) throw new ArchiveUpdateConflictException();
        if (file.ExpiresAt <= DateTimeOffset.UtcNow) throw new AuthorizationChangedException();
        var drive = new DriveRef(file.DriveKind, file.DriveOwnerId, file.TenantId, file.DepartmentId);
        if (await placement.IsUploadLockedAsync(drive, ct)) throw new UploadQuotaExceededException("Storage quota is locked.");
        return file;
    }

    public async Task<ArchiveUpdateStatus> StartAsync(FileAccessContext context, Guid id, long version, string path,
        string conflict, string key, IReadOnlyList<ArchiveSource> sources, IReadOnlyList<string> directories, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200 || conflict is not ("keepBoth" or "skip" or "replace")
            || path.Length > 512) throw new ArgumentException("Invalid archive update request.");
        var file = await FileAsync(context, id, ct);
        if (!await CanWriteAsync(context, file, ct) || await access.CheckAsync(context, id, PermissionNames.FileRead, ct) is null)
            throw new AuthorizationChangedException();
        if (path != "" && !await db.ArchiveMembers.IgnoreQueryFilters().AnyAsync(m => m.PackageFileId == id
            && m.TenantId == context.TenantId && m.DocumentVersion == version && m.IsDirectory && m.Path == path, ct))
            throw new ArgumentException("Destination directory does not exist.");
        var built = await updater.BuildAdditionsAsync(sources, directories, MaxBytes, ct);
        await using var payload = built.Content;
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(payload, ct)); payload.Position = 0;
        // ZIP timestamps are not an idempotency input: hash the actual member contents and canonical manifest.
        // The builder fixes entry timestamps, so byte-identical uploads yield identical digests.
        var payloadHash = Hash(JsonSerializer.Serialize(new { id, version, path, conflict, digest }));
        var keyHash = Hash(key);
        var previous = await db.ArchiveUpdateOperations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.TenantId == context.TenantId && x.ActorId == context.Actor.UserId && x.KeyHash == keyHash, ct);
        if (previous is not null)
        {
            if (previous.PayloadHash != payloadHash) throw new ArchiveUpdateConflictException();
            return ToStatus(previous);
        }
        await RequireAsync(context, id, version, ct);
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == file.StorageProviderId && p.IsActive, ct);
        var storage = storageFactory.CreateService(provider);
        using var storageOwner = storage as IDisposable;
        if (storage is not IIntentObjectStorage intent || storage is not IRangeObjectStorage)
            throw new ArgumentException("Storage does not support recoverable ZIP updates.");
        var expanded = checked((file.OriginalSizeBytes ?? 0) + built.Members.Sum(m => m.SizeBytes));
        var oldPaths = await db.ArchiveMembers.IgnoreQueryFilters().Where(m => m.PackageFileId == id
            && m.TenantId == context.TenantId && m.DocumentVersion == version).Select(m => m.Path).ToArrayAsync(ct);
        var metadataBound = checked(1024L + oldPaths.Sum(p => Encoding.UTF8.GetByteCount(p) * 2L + 256)
            + built.Members.Sum(m => Encoding.UTF8.GetByteCount(path + "/" + m.Path) * 2L + 256));
        var outputBound = Math.Min(MaxBytes, checked(expanded + expanded / 50 + metadataBound));
        var job = new ArchiveUpdateOperation { TenantId = context.TenantId, ActorId = context.Actor.UserId,
            SessionId = context.Actor.SessionId, FileId = id, ExpectedVersion = version, FolderId = file.FolderId,
            DriveOwnerId = file.DriveOwnerId, ProviderId = provider.Id, AllocationId = file.QuotaAllocationId!.Value,
            TargetPath = path, Conflict = conflict, KeyHash = keyHash, PayloadHash = payloadHash,
            ManifestJson = JsonSerializer.Serialize(built.Members), AdditionSize = payload.Length,
            ReservedBytes = checked(payload.Length + outputBound), ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            LeaseId = Guid.NewGuid(), LeasedUntil = DateTimeOffset.UtcNow.AddMinutes(2) };
        job.ParentKey = await folders.EnsureFolderAsync(provider, storage,
            file.FolderId is Guid folderId ? StorageNode.ForFolder(folderId) : StorageNode.DriveRoot(file.DriveKind, file.DriveOwnerId), ct);
        try { await TransactionAsync(async () =>
        {
            await UploadLifecycleFence.AcquireAsync(db, context.Actor.UserId, ct);
            await LockFileAsync(id, ct);
            await RequireAsync(context, id, version, ct);
            if (await db.ArchiveUpdateOperations.IgnoreQueryFilters().CountAsync(x => x.ActorId == job.ActorId
                && (x.Status == "Preparing" || x.Status == "Queued" || x.Status == "Running"), ct)
                >= options.Value.Upload.MaxActiveLargeSessionsPerUser) throw new ArgumentException("Too many active uploads.");
            await ReservePhysicalAsync(provider.Id, job.ReservedBytes, ct);
            db.ArchiveUpdateOperations.Add(job);
            await db.SaveChangesAsync(ct);
        }, ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var replay = await db.ArchiveUpdateOperations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
                x.TenantId == context.TenantId && x.ActorId == context.Actor.UserId && x.KeyHash == keyHash, ct);
            if (replay is null) throw;
            if (replay.PayloadHash != payloadHash) throw new ArchiveUpdateConflictException();
            return ToStatus(replay);
        }
        // Persist intent before the remote write, enabling recovery after a lost acknowledgement.
        var additionKey = await stagingLease.UploadAsync(job.Id, job.LeaseId!.Value,
            token => intent.UploadForIntentAsync(payload, job.Id, "application/zip", job.ParentKey, token), ct);
        if (db.Database.IsRelational())
            await db.ArchiveUpdateOperations.Where(x => x.Id == job.Id && x.Status == "Preparing")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AdditionKey, additionKey).SetProperty(x => x.Status, "Queued")
                    .SetProperty(x => x.LeasedUntil, (DateTimeOffset?)null), ct);
        else
        {
            await db.ChangeTracker.Entries<ArchiveUpdateOperation>().Single(e => e.Entity.Id == job.Id).ReloadAsync(ct);
            if (job.Status == "Preparing") { job.AdditionKey = additionKey; job.Status = "Queued"; job.LeasedUntil = null; await db.SaveChangesAsync(ct); }
        }
        return ToStatus(await db.ArchiveUpdateOperations.AsNoTracking().SingleAsync(x => x.Id == job.Id, ct));
    }

    public async Task RecoverPreparingAsync(Guid id, CancellationToken ct)
    {
        var job = await db.ArchiveUpdateOperations.IgnoreQueryFilters().SingleAsync(x => x.Id == id, ct);
        if (job.Status != "Preparing" || job.LeasedUntil > DateTimeOffset.UtcNow) return;
        var provider = await db.StorageProviders.IgnoreQueryFilters().SingleAsync(p => p.Id == job.ProviderId, ct);
        var storage = storageFactory.CreateService(provider); using var owner = storage as IDisposable;
        if (storage is not IIntentObjectStorage intent) return;
        var objects = await intent.FindIntentObjectsAsync(job.Id, job.ParentKey, ct);
        if (objects.Count != 1) return; // Incomplete uploads remain invisible; expiry handles abandoned requests.
        if (db.Database.IsRelational())
            await db.ArchiveUpdateOperations.Where(x => x.Id == id && x.Status == "Preparing")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AdditionKey, objects[0]).SetProperty(x => x.Status, "Queued")
                    .SetProperty(x => x.LeasedUntil, (DateTimeOffset?)null), ct);
        else if (job.Status == "Preparing") { job.AdditionKey = objects[0]; job.Status = "Queued"; job.LeasedUntil = null; await db.SaveChangesAsync(ct); }
    }

    public async Task<ArchiveUpdateStatus?> StatusAsync(FileAccessContext context, Guid id, CancellationToken ct)
    {
        var job = await db.ArchiveUpdateOperations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == id && x.TenantId == context.TenantId && x.ActorId == context.Actor.UserId, ct);
        return job is null ? null : ToStatus(job);
    }

    public async Task<bool> CancelAsync(FileAccessContext context, Guid id, CancellationToken ct)
    {
        var job = await db.ArchiveUpdateOperations.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == id
            && x.TenantId == context.TenantId && x.ActorId == context.Actor.UserId, ct);
        if (job is null) return false;
        await TransactionAsync(async () =>
        {
            await LockJobAsync(id, ct);
            await db.ChangeTracker.Entries<ArchiveUpdateOperation>().Single(e => e.Entity.Id == id).ReloadAsync(ct);
            if (job.Status is "Preparing" or "Queued" or "Running") job.Status = "Cancelled";
            await db.SaveChangesAsync(ct);
        }, ct);
        return true;
    }

    public async Task ProcessAsync(Guid id, Guid lease, CancellationToken ct)
    {
        var job = await db.ArchiveUpdateOperations.IgnoreQueryFilters().SingleAsync(x => x.Id == id, ct);
        if (job.Status != "Running" || job.LeaseId != lease || job.LeasedUntil <= DateTimeOffset.UtcNow) return;
        var context = new FileAccessContext(new(job.ActorId, job.SessionId), job.TenantId);
        var file = await RequireAsync(context, job.FileId, job.ExpectedVersion, ct);
        AssertLocation(job, file);
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == job.ProviderId && p.IsActive, ct);
        var storage = storageFactory.CreateService(provider);
        using var storageOwner = storage as IDisposable;
        if (storage is not IRangeObjectStorage ranges || storage is not IIntentObjectStorage intent || job.AdditionKey is null)
            throw new InvalidDataException("ZIP update storage is unavailable.");
        var original = await db.ArchiveMembers.IgnoreQueryFilters().AsNoTracking().Where(m => m.PackageFileId == file.Id
            && m.TenantId == job.TenantId && m.DocumentVersion == job.ExpectedVersion)
            .Select(m => new ArchiveManifestItem(m.Path, m.ParentPath, m.Name, m.IsDirectory, m.SizeBytes)).ToArrayAsync(ct);
        if (original.Length == 0) throw new InvalidDataException("Package manifest is unavailable.");
        var additions = JsonSerializer.Deserialize<ArchiveManifestItem[]>(job.ManifestJson) ?? throw new InvalidDataException();
        var built = await updater.MergeAsync(ranges, file.StorageKey, file.SizeBytes, original, job.AdditionKey,
            job.AdditionSize, additions, job.TargetPath, job.Conflict, Math.Min(MaxBytes, job.ReservedBytes - job.AdditionSize), ct);
        await using var output = built.Content;
        var scan = await scanner.ScanStreamAsync(output, ct);
        if (!scan.ScanSucceeded || scan.IsInfected) throw new ArchiveUpdateScanException();
        output.Position = 0;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(output, ct)).ToLowerInvariant(); output.Position = 0;
        // Check before the physical mutation. No post-mutation Drive probing.
        await RequireAsync(context, job.FileId, job.ExpectedVersion, ct);
        var outputKey = await intent.UploadForIntentAsync(output, job.OutputIntentId, "application/zip", job.ParentKey, ct);
        // Fence acknowledgements as well as publication: an expired worker must
        // never overwrite the key of a version published by its successor.
        var acknowledgements = db.ArchiveUpdateOperations.Where(x => x.Id == job.Id && x.Status == "Running"
            && x.LeaseId == lease && x.LeasedUntil > DateTimeOffset.UtcNow);
        if (db.Database.IsRelational())
        {
            if (await acknowledgements.ExecuteUpdateAsync(s => s.SetProperty(x => x.OutputKey, outputKey), ct) != 1)
                throw new ArchiveUpdateConflictException();
            await db.ChangeTracker.Entries<ArchiveUpdateOperation>().Single(e => e.Entity.Id == job.Id).ReloadAsync(ct);
        }
        else
        {
            if (!await acknowledgements.AnyAsync(ct)) throw new ArchiveUpdateConflictException();
            job.OutputKey = outputKey; await db.SaveChangesAsync(ct);
        }
        await TransactionAsync(async () =>
        {
            await UploadLifecycleFence.AcquireAsync(db, job.ActorId, ct);
            await LockFileAsync(job.FileId, ct);
            var current = await RequireAsync(context, job.FileId, job.ExpectedVersion, ct);
            AssertLocation(job, current);
            await LockJobAsync(job.Id, ct);
            var live = await db.ArchiveUpdateOperations.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == job.Id, ct);
            if (live.Status != "Running" || live.LeaseId != lease || live.LeasedUntil <= DateTimeOffset.UtcNow)
                throw new ArchiveUpdateConflictException();
            var old = await db.FileContentVersions.IgnoreQueryFilters().SingleAsync(v => v.FileId == current.Id
                && v.TenantId == job.TenantId && v.DocumentVersion == current.DocumentVersion, ct);
            if (old.ObjectKey != current.StorageKey || old.ProviderId != job.ProviderId || old.RetainedStagingBytes != 0
                || old.ScanStatus != FileScanStatus.Clean || old.PhysicalStorageDeletedAt != null) throw new ArchiveUpdateConflictException();
            long delta = output.Length - current.SizeBytes;
            if (delta > 0) await quota.ReserveAllocationAsync(job.AllocationId, delta, ct);
            else if (delta < 0) await quota.ReleaseAllocationAsync(job.AllocationId, -delta, ct);
            // Existing object becomes a retained version, not a free/deleted object.
            await quota.AdjustStagingAsync(job.ProviderId, checked(job.AdditionSize + current.SizeBytes - job.ReservedBytes), StagingLimit, ct);
            old.RetainedStagingBytes = current.SizeBytes;
            var next = checked(current.DocumentVersion + 1);
            // Attach the freshly checked row, never a stale request-time tracked FileEntry.
            var tracked = db.ChangeTracker.Entries<FileEntry>().FirstOrDefault(e => e.Entity.Id == current.Id);
            if (tracked is not null) tracked.State = EntityState.Detached;
            db.FileEntries.Attach(current);
            current.DocumentVersion = next; current.StorageKey = job.OutputKey!; current.SizeBytes = output.Length;
            current.Hash = hash; current.OriginalSizeBytes = built.Members.Sum(m => m.SizeBytes);
            current.ActiveSearchGenerationId = null; current.SetUpdatedAt();
            db.FileContentVersions.Add(new FileContentVersion { TenantId = job.TenantId, FileId = current.Id,
                DocumentVersion = next, ProviderId = job.ProviderId, ObjectKey = current.StorageKey, Hash = hash,
                SizeBytes = output.Length, ContentType = current.ContentType, ScanStatus = FileScanStatus.Clean, PersistStatus = PersistStatus.Persisted });
            db.ArchiveMembers.AddRange(built.Members.Select(m => new ArchiveMember { TenantId = job.TenantId,
                PackageFileId = current.Id, DocumentVersion = next, Path = m.Path, ParentPath = m.ParentPath,
                Name = m.Name, IsDirectory = m.IsDirectory, SizeBytes = m.SizeBytes }));
            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage { TenantId = job.TenantId, FileId = current.Id,
                DocumentVersion = next, EventType = "DocumentContentChanged", IdempotencyKey = $"archive-add:{job.Id:N}", Payload = "{}" });
            db.AuditLogs.Add(new AuditLog { TenantId = job.TenantId, UserId = job.ActorId, Action = "ArchiveFilesAdded",
                EntityName = "FileEntry", EntityId = current.Id, Details = $"OperationId={job.Id};DocumentVersion={next}" });
            job.ReservedBytes = job.AdditionSize; job.Status = "Completed"; job.PublishedVersion = next;
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    public async Task CleanupAsync(Guid id, CancellationToken ct)
    {
        var job = await db.ArchiveUpdateOperations.IgnoreQueryFilters().SingleAsync(x => x.Id == id, ct);
        if (job.CleanedAt is not null || job.Status is not ("Completed" or "Failed" or "Cancelled")
            || job.LeasedUntil > DateTimeOffset.UtcNow) return;
        var provider = await db.StorageProviders.IgnoreQueryFilters().SingleAsync(p => p.Id == job.ProviderId, ct);
        var storage = storageFactory.CreateService(provider);
        using var storageOwner = storage as IDisposable;
        if (storage is not IIntentObjectStorage intent) throw new InvalidOperationException("Recovery storage is unavailable.");
        foreach (var key in await intent.FindIntentObjectsAsync(job.Id, job.ParentKey, ct))
            if (!await storage.DeleteFileAsync(key, ct)) throw new IOException("Staged ZIP deletion failed.");
        foreach (var key in await intent.FindIntentObjectsAsync(job.OutputIntentId, job.ParentKey, ct))
        {
            // A successfully published ZIP remains a version even after a later update/rollback.
            if (job.Status == "Completed" && key == job.OutputKey) continue;
            if (!await storage.DeleteFileAsync(key, ct)) throw new IOException("Unpublished ZIP deletion failed.");
        }
        await TransactionAsync(async () =>
        {
            await LockJobAsync(id, ct);
            await db.ChangeTracker.Entries<ArchiveUpdateOperation>().Single(e => e.Entity.Id == id).ReloadAsync(ct);
            if (job.CleanedAt is not null) return;
            await quota.ReleaseStagingAsync(job.ProviderId, job.ReservedBytes, ct);
            job.ReservedBytes = 0; job.CleanedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    private static void AssertLocation(ArchiveUpdateOperation job, FileEntry file)
    {
        if (file.StorageProviderId != job.ProviderId || file.QuotaAllocationId != job.AllocationId
            || file.FolderId != job.FolderId || file.DriveOwnerId != job.DriveOwnerId) throw new ArchiveUpdateConflictException();
    }

    private async Task ReservePhysicalAsync(Guid providerId, long bytes, CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            if (await db.StorageProviders.IgnoreQueryFilters().Where(p => p.Id == providerId && p.IsActive
                && p.StagingUsedBytes <= StagingLimit - bytes && (p.TotalCapacityBytes <= 0
                    || p.TotalCapacityBytes - p.ExternalUsedBytes - p.UsedCapacityBytes - p.StagingUsedBytes >= bytes))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.StagingUsedBytes, p => p.StagingUsedBytes + bytes), ct) != 1)
                throw new UploadQuotaExceededException("Insufficient temporary provider capacity.");
        }
        else
        {
            var provider = await db.StorageProviders.IgnoreQueryFilters().SingleAsync(p => p.Id == providerId, ct);
            if (provider.TotalCapacityBytes > 0 && ProviderCapacity.RealFreeBytes(provider) - provider.StagingUsedBytes < bytes)
                throw new UploadQuotaExceededException("Insufficient temporary provider capacity.");
            await quota.ReserveStagingAsync(providerId, bytes, StagingLimit, ct);
        }
    }

    private async Task LockFileAsync(Guid id, CancellationToken ct)
    {
        if (db.Database.IsRelational()) await db.FileEntries.FromSqlInterpolated($"SELECT * FROM `FileEntries` WHERE `Id` = {id} FOR UPDATE")
            .IgnoreQueryFilters().AsNoTracking().ToArrayAsync(ct);
    }
    public async Task LockJobAsync(Guid id, CancellationToken ct)
    {
        if (db.Database.IsRelational()) await db.ArchiveUpdateOperations.FromSqlInterpolated($"SELECT * FROM `ArchiveUpdateOperations` WHERE `Id` = {id} FOR UPDATE")
            .IgnoreQueryFilters().AsNoTracking().ToArrayAsync(ct);
    }
    public async Task TransactionAsync(Func<Task> action, CancellationToken ct)
    {
        // Never retry tracked application mutations or remote writes implicitly.
        if (!db.Database.IsRelational()) { await action(); return; }
        var strategy = new NonRetryingExecutionStrategy(db.Database.GetService<ExecutionStrategyDependencies>());
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await action(); await tx.CommitAsync(ct);
        });
    }
}

public sealed class ArchiveUpdateScanException() : Exception("ZIP failed security scanning.");
