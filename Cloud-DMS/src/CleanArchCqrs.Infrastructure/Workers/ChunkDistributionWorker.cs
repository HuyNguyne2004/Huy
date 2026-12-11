using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// B.3 (Đợt 2): đọc FileContentVersion còn Staging (MinioObjectKey != null), quét virus, rồi phân phối
/// từng FileChunk lên Drive provider đích. Sau khi tất cả chunk OnDrive thì đánh dấu Persisted và xoá
/// object trên MinIO.
/// </summary>
public sealed class ChunkDistributionWorker(IServiceScopeFactory scopes, ILogger<ChunkDistributionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try { await RunOneBatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "ChunkDistributionWorker batch failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOneBatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var minio = scope.ServiceProvider.GetRequiredService<IMinioBufferService>();
        var storageFactory = scope.ServiceProvider.GetRequiredService<IStorageServiceFactory>();
        var scanner = scope.ServiceProvider.GetRequiredService<IVirusScannerService>();
        var folders = scope.ServiceProvider.GetRequiredService<IExternalFolderService>();
        await ProcessBatchAsync(db, minio, storageFactory, scanner, folders, ct);
    }

    /// <summary>
    /// Public so unit tests (EF InMemory) can drive one processing cycle directly.
    /// </summary>
    public async Task ProcessBatchAsync(
        AppDbContext db,
        IMinioBufferService minio,
        IStorageServiceFactory storageFactory,
        IVirusScannerService scanner,
        IExternalFolderService externalFolders,
        CancellationToken ct)
    {
        var quota = new UploadQuota(db);

        // T7 ruling: use MinioObjectKey != null to identify MinIO-buffered versions.
        var versions = await db.FileContentVersions.IgnoreQueryFilters()
            .Where(v => v.MinioObjectKey != null)
            .OrderBy(v => v.CreatedAt)
            .Take(20)
            .ToListAsync(ct);

        foreach (var version in versions)
        {
            try
            {
                await ProcessVersionAsync(db, minio, storageFactory, scanner, externalFolders, quota, version, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "ChunkDistributionWorker skipping version {VersionId} after error.", version.Id);
            }
        }
    }

    private async Task ProcessVersionAsync(
        AppDbContext db,
        IMinioBufferService minio,
        IStorageServiceFactory storageFactory,
        IVirusScannerService scanner,
        IExternalFolderService externalFolders,
        UploadQuota quota,
        Domain.Entities.FileContentVersion version,
        CancellationToken ct)
    {
        var minioKey = version.MinioObjectKey!;

        // --- I4: skip deleted / purging files mid-distribution ---
        var fileEntry = await db.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == version.FileId, ct);
        if (fileEntry == null || fileEntry.IsDeleted
            || fileEntry.Lifecycle == FileLifecycle.Purging || fileEntry.Lifecycle == FileLifecycle.Purged)
        {
            try { await minio.DeleteAsync(minioKey, ct); } catch { }
            version.MinioObjectKey = null;
            version.PersistStatus = PersistStatus.Persisted;
            await db.SaveChangesAsync(ct);
            return;
        }

        // --- Step 1: scan if still Pending ---
        if (version.ScanStatus == FileScanStatus.Pending)
        {
            await using var stream = await minio.DownloadAsync(minioKey, ct);
            var result = await scanner.ScanStreamAsync(stream, ct);
            version.ScanStatus = result.IsInfected ? FileScanStatus.Infected
                : result.ScanSucceeded ? FileScanStatus.Clean
                : FileScanStatus.Failed;
            if (fileEntry.DocumentVersion == version.DocumentVersion)
            {
                fileEntry.ScanStatus = version.ScanStatus.ToString();
            }
            await db.SaveChangesAsync(ct);
        }

        // --- Step 2: infected → cleanup and return ---
        if (version.ScanStatus == FileScanStatus.Infected)
        {
            await HandleInfectedVersionAsync(db, minio, quota, version, minioKey, ct);
            return;
        }

        // Skip versions that are not ready to distribute (e.g. scan Failed — retry next cycle).
        if (version.ScanStatus != FileScanStatus.Clean && version.ScanStatus != FileScanStatus.TooLargeToScan)
            return;

        // --- Step 3: distribute Pending chunks to their drive providers ---
        var chunks = await db.FileChunks.IgnoreQueryFilters()
            .Where(c => c.FileContentVersionId == version.Id)
            .OrderBy(c => c.SequenceNumber)
            .ToListAsync(ct);

        // C3: a version with no chunk rows is not ready — skip to avoid marking Persisted on empty list.
        if (chunks.Count == 0)
        {
            logger.LogWarning("Version {Id} has no chunks, skipping distribution.", version.Id);
            return;
        }

        foreach (var chunk in chunks.Where(c => c.Status == ChunkStatus.Pending))
        {
            try
            {
                await DistributeChunkAsync(db, minio, storageFactory, externalFolders, version, chunk, fileEntry, minioKey, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to distribute chunk {ChunkId} of version {VersionId}.", chunk.Id, version.Id);
                // Leave chunk as Pending; next run retries.
            }
        }

        // --- Step 4: if all chunks are OnDrive, mark Persisted and clean up MinIO ---
        var allOnDrive = chunks.All(c => c.Status == ChunkStatus.OnDrive);
        if (allOnDrive)
        {
            var primaryChunk = chunks[0];
            if (primaryChunk.StorageProviderId.HasValue)
            {
                version.ProviderId = primaryChunk.StorageProviderId;
                version.ObjectKey = primaryChunk.ObjectKey;
                if (fileEntry.DocumentVersion == version.DocumentVersion)
                {
                    fileEntry.StorageProviderId = primaryChunk.StorageProviderId;
                    fileEntry.StorageKey = primaryChunk.ObjectKey;
                    fileEntry.ScanStatus = version.ScanStatus.ToString();
                    fileEntry.SetUpdatedAt();
                }
            }
            version.PersistStatus = PersistStatus.Persisted;
            await db.SaveChangesAsync(ct);
            try { await minio.DeleteAsync(minioKey, ct); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not delete MinIO object {Key} after Persisted.", minioKey); }
            version.MinioObjectKey = null;
            await db.SaveChangesAsync(ct);
        }
    }

    private static async Task DistributeChunkAsync(
        AppDbContext db,
        IMinioBufferService minio,
        IStorageServiceFactory storageFactory,
        IExternalFolderService externalFolders,
        Domain.Entities.FileContentVersion version,
        Domain.Entities.FileChunk chunk,
        Domain.Entities.FileEntry? file,
        string minioKey,
        CancellationToken ct)
    {
        // Resolve provider from allocation (StorageProviderId is null while Pending).
        var alloc = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == chunk.AllocationId, ct);
        if (alloc?.StorageProviderId is not Guid providerId) return;

        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == providerId, ct);
        if (provider is null || !provider.IsActive) return;

        var storage = storageFactory.CreateService(provider);

        // Determine physical folder on provider.
        string? folderId = null;
        if (file is not null)
        {
            var node = file.FolderId.HasValue
                ? StorageNode.ForFolder(file.FolderId.Value)
                : StorageNode.DriveRoot(file.DriveKind, file.DriveOwnerId);
            folderId = await externalFolders.EnsureFolderAsync(provider, storage, node, ct);
        }

        // Tên phẳng, không chứa '/': OneDrive ItemWithPath biến mỗi đoạn '/' thành một thư mục lồng nhau.
        // Vị trí đã do folderId quyết định; version.Id + SequenceNumber đủ để không trùng tên.
        var objectKey = $"{version.Id:N}-{chunk.SequenceNumber}.zip";
        await using var chunkStream = await minio.OpenRangeAsync(minioKey, chunk.Offset, chunk.SizeBytes, ct);
        var driveKey = await storage.UploadFileAsync(chunkStream, objectKey, "application/zip", folderId, ct);

        chunk.ObjectKey = driveKey;
        chunk.StorageProviderId = providerId;
        chunk.Status = ChunkStatus.OnDrive;
        await db.SaveChangesAsync(ct);
    }

    private static async Task HandleInfectedVersionAsync(
        AppDbContext db,
        IMinioBufferService minio,
        UploadQuota quota,
        Domain.Entities.FileContentVersion version,
        string minioKey,
        CancellationToken ct)
    {
        var chunks = await db.FileChunks.IgnoreQueryFilters()
            .Where(c => c.FileContentVersionId == version.Id)
            .ToListAsync(ct);

        foreach (var chunk in chunks)
        {
            chunk.Status = ChunkStatus.Failed;
            // Release the allocation reserved for this chunk.
            await quota.ReleaseAllocationAsync(chunk.AllocationId, chunk.SizeBytes, ct);
        }

        // I5: mark FileEntry as infected and purged so a later purge does not re-release quota.
        var fileEntry = await db.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == version.FileId, ct);
        if (fileEntry != null)
        {
            fileEntry.ScanStatus = FileScanStatus.Infected.ToString();
            fileEntry.IsDeleted = true;
            fileEntry.Lifecycle = FileLifecycle.Purged;
        }

        version.PhysicalStorageDeletedAt = DateTimeOffset.UtcNow;
        version.MinioObjectKey = null;
        await db.SaveChangesAsync(ct);

        try { await minio.DeleteAsync(minioKey, ct); }
        catch { /* Best-effort; MinIO lifecycle policy will clean it up eventually. */ }
    }
}
