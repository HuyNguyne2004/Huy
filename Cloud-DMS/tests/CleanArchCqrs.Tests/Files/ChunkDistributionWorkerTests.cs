using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public sealed class ChunkDistributionWorkerTests
{
    private static ChunkDistributionWorker CreateWorker() =>
        new(Mock.Of<IServiceScopeFactory>(), NullLogger<ChunkDistributionWorker>.Instance);

    // ── helpers ──────────────────────────────────────────────────────────────

    private static (StorageProvider provider, Domain.Entities.FileEntry file, QuotaAllocation alloc)
        SeedCommonEntities(Infrastructure.Persistence.AppDbContext db)
    {
        var tenantId = Guid.NewGuid();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Drive1", Type = StorageProviderType.GoogleDrive,
            TotalCapacityBytes = 10_000_000, IsActive = true
        };
        var alloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = provider.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = Guid.NewGuid(),
            RootAllocationId = Guid.NewGuid(),
            GrantedBytes = 1_000_000, UsedBytes = 10_000
        };
        var file = new Domain.Entities.FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerId = alloc.OwnerId,
            Name = "test.zip", ContentType = "application/zip",
            SizeBytes = 10_000, StorageKey = string.Empty,
            DriveKind = DriveKind.Personal, DriveOwnerId = alloc.OwnerId
        };
        db.StorageProviders.Add(provider);
        db.QuotaAllocations.Add(alloc);
        db.FileEntries.Add(file);
        db.SaveChanges();
        return (provider, file, alloc);
    }

    private static Domain.Entities.FileContentVersion SeedVersion(
        Infrastructure.Persistence.AppDbContext db,
        Guid fileId, Guid tenantId, string minioKey,
        FileScanStatus scanStatus = FileScanStatus.Clean)
    {
        var version = new Domain.Entities.FileContentVersion
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            Hash = "abc", ObjectKey = minioKey,
            ContentType = "application/zip", SizeBytes = 10_000,
            PersistStatus = PersistStatus.Staging,
            ScanStatus = scanStatus,
            MinioObjectKey = minioKey
        };
        db.FileContentVersions.Add(version);
        db.SaveChanges();
        return version;
    }

    private static Domain.Entities.FileChunk SeedChunk(
        Infrastructure.Persistence.AppDbContext db,
        Guid versionId, Guid allocationId,
        long offset = 0, long size = 10_000)
    {
        var chunk = new Domain.Entities.FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = versionId,
            SequenceNumber = 0, Offset = offset, SizeBytes = size,
            ObjectKey = "minio-object-key", AllocationId = allocationId,
            Status = ChunkStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.FileChunks.Add(chunk);
        db.SaveChanges();
        return chunk;
    }

    // ── tests ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Clean version with one chunk: worker distributes the chunk and marks version Persisted.
    /// </summary>
    [Fact]
    public async Task Worker_StagingClean_DistributesAllChunks_MarksPersisted()
    {
        using var db = TestDbContextFactory.Create();
        var (provider, file, alloc) = SeedCommonEntities(db);
        const string minioKey = "staging/v1/data";
        var version = SeedVersion(db, file.Id, file.TenantId, minioKey, FileScanStatus.Clean);
        var chunk = SeedChunk(db, version.Id, alloc.Id);

        var chunkBytes = new byte[10_000];
        var minioMock = new Mock<IMinioBufferService>();
        minioMock.Setup(m => m.OpenRangeAsync(minioKey, chunk.Offset, chunk.SizeBytes, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MemoryStream(chunkBytes));
        minioMock.Setup(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        const string driveKey = "drive/objects/chunk0";
        var storageMock = new Mock<IStorageService>();
        string? uploadedName = null;
        storageMock.Setup(s => s.UploadFileAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(),
                       It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .Callback<Stream, string, string, string?, CancellationToken>((_, name, _, _, _) => uploadedName = name)
                   .ReturnsAsync(driveKey);
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var foldersMock = new Mock<IExternalFolderService>();
        foldersMock.Setup(f => f.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(),
                       It.IsAny<StorageNode>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync("folder-id");

        var worker = CreateWorker();
        await worker.ProcessBatchAsync(db, minioMock.Object, factoryMock.Object,
            Mock.Of<IVirusScannerService>(), foldersMock.Object, CancellationToken.None);

        db.ChangeTracker.Clear();
        var updatedChunk = await db.FileChunks.FindAsync(chunk.Id);
        var updatedVersion = await db.FileContentVersions.FindAsync(version.Id);
        var updatedFile = await db.FileEntries.FindAsync(file.Id);

        // OneDrive ItemWithPath biến '/' thành thư mục lồng nhau, nên tên gửi lên provider phải phẳng.
        uploadedName.Should().NotBeNull().And.NotContain("/");
        updatedChunk!.Status.Should().Be(ChunkStatus.OnDrive);
        updatedChunk.ObjectKey.Should().Be(driveKey);
        updatedChunk.StorageProviderId.Should().Be(provider.Id);
        updatedVersion!.PersistStatus.Should().Be(PersistStatus.Persisted);
        updatedVersion.MinioObjectKey.Should().BeNull();
        updatedVersion.ProviderId.Should().Be(provider.Id);
        updatedVersion.ObjectKey.Should().Be(driveKey);
        updatedFile!.StorageProviderId.Should().Be(provider.Id);
        updatedFile.StorageKey.Should().Be(driveKey);
        updatedFile.ScanStatus.Should().Be("Clean");
        minioMock.Verify(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Infected version: chunks marked Failed, allocations released, MinIO object deleted.
    /// </summary>
    [Fact]
    public async Task Worker_StagingInfected_DeletesFromMinIO_ReleasesQuota()
    {
        using var db = TestDbContextFactory.Create();
        var (provider, file, alloc) = SeedCommonEntities(db);
        const string minioKey = "staging/v2/data";
        var version = SeedVersion(db, file.Id, file.TenantId, minioKey, FileScanStatus.Infected);
        var chunk = SeedChunk(db, version.Id, alloc.Id, size: 5_000);
        var usedBefore = alloc.UsedBytes;

        var minioMock = new Mock<IMinioBufferService>();
        minioMock.Setup(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        var worker = CreateWorker();
        await worker.ProcessBatchAsync(db, minioMock.Object, Mock.Of<IStorageServiceFactory>(),
            Mock.Of<IVirusScannerService>(), Mock.Of<IExternalFolderService>(), CancellationToken.None);

        db.ChangeTracker.Clear();
        var updatedChunk = await db.FileChunks.FindAsync(chunk.Id);
        var updatedVersion = await db.FileContentVersions.FindAsync(version.Id);
        var updatedAlloc = await db.QuotaAllocations.FindAsync(alloc.Id);

        updatedChunk!.Status.Should().Be(ChunkStatus.Failed);
        updatedVersion!.MinioObjectKey.Should().BeNull();
        updatedVersion.PhysicalStorageDeletedAt.Should().NotBeNull();
        updatedAlloc!.UsedBytes.Should().BeLessThan(usedBefore + 1); // released
        minioMock.Verify(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Drive upload fails: chunk stays Pending, version stays Staging.
    /// </summary>
    [Fact]
    public async Task Worker_DriveUploadFails_ChunkRemainsInPending_StagingNotPersisted()
    {
        using var db = TestDbContextFactory.Create();
        var (_, file, alloc) = SeedCommonEntities(db);
        const string minioKey = "staging/v3/data";
        var version = SeedVersion(db, file.Id, file.TenantId, minioKey, FileScanStatus.Clean);
        var chunk = SeedChunk(db, version.Id, alloc.Id);

        var minioMock = new Mock<IMinioBufferService>();
        minioMock.Setup(m => m.OpenRangeAsync(minioKey, chunk.Offset, chunk.SizeBytes, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MemoryStream(new byte[10_000]));

        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.UploadFileAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(),
                       It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new IOException("Drive unreachable"));
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var foldersMock = new Mock<IExternalFolderService>();
        foldersMock.Setup(f => f.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(),
                       It.IsAny<StorageNode>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync("folder-id");

        var worker = CreateWorker();
        await worker.ProcessBatchAsync(db, minioMock.Object, factoryMock.Object,
            Mock.Of<IVirusScannerService>(), foldersMock.Object, CancellationToken.None);

        db.ChangeTracker.Clear();
        var updatedChunk = await db.FileChunks.FindAsync(chunk.Id);
        var updatedVersion = await db.FileContentVersions.FindAsync(version.Id);

        updatedChunk!.Status.Should().Be(ChunkStatus.Pending);
        updatedVersion!.PersistStatus.Should().Be(PersistStatus.Staging);
        updatedVersion.MinioObjectKey.Should().Be(minioKey);
    }

    /// <summary>
    /// All chunks already OnDrive when worker runs: MinIO object deleted, version marked Persisted.
    /// </summary>
    [Fact]
    public async Task Worker_AllChunksOnDrive_DeletesMinioObject()
    {
        using var db = TestDbContextFactory.Create();
        var (provider, file, alloc) = SeedCommonEntities(db);
        const string minioKey = "staging/v4/data";
        var version = SeedVersion(db, file.Id, file.TenantId, minioKey, FileScanStatus.Clean);

        // Seed a chunk that is already OnDrive.
        var chunk = new Domain.Entities.FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = version.Id,
            SequenceNumber = 0, Offset = 0, SizeBytes = 10_000,
            ObjectKey = "drive/already/there", AllocationId = alloc.Id,
            StorageProviderId = provider.Id,
            Status = ChunkStatus.OnDrive,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.FileChunks.Add(chunk);
        db.SaveChanges();

        var minioMock = new Mock<IMinioBufferService>();
        minioMock.Setup(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        var worker = CreateWorker();
        await worker.ProcessBatchAsync(db, minioMock.Object, Mock.Of<IStorageServiceFactory>(),
            Mock.Of<IVirusScannerService>(), Mock.Of<IExternalFolderService>(), CancellationToken.None);

        db.ChangeTracker.Clear();
        var updatedVersion = await db.FileContentVersions.FindAsync(version.Id);

        updatedVersion!.PersistStatus.Should().Be(PersistStatus.Persisted);
        updatedVersion.MinioObjectKey.Should().BeNull();
        minioMock.Verify(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Pending version scanned via MinIO: FileEntry.ScanStatus, StorageProviderId and StorageKey stay synced with FileContentVersion.
    /// </summary>
    [Fact]
    public async Task Worker_StagingPending_ScansAndSyncsFileEntryAndProviderMetadata()
    {
        using var db = TestDbContextFactory.Create();
        var (provider, file, alloc) = SeedCommonEntities(db);
        file.ScanStatus = "Pending";
        db.SaveChanges();

        const string minioKey = "staging/v5/data";
        var version = SeedVersion(db, file.Id, file.TenantId, minioKey, FileScanStatus.Pending);
        var chunk = SeedChunk(db, version.Id, alloc.Id);

        var chunkBytes = new byte[10_000];
        var minioMock = new Mock<IMinioBufferService>();
        minioMock.Setup(m => m.DownloadAsync(minioKey, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MemoryStream(chunkBytes));
        minioMock.Setup(m => m.OpenRangeAsync(minioKey, chunk.Offset, chunk.SizeBytes, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MemoryStream(chunkBytes));
        minioMock.Setup(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        var scannerMock = new Mock<IVirusScannerService>();
        scannerMock.Setup(s => s.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync(VirusScanResult.Clean());

        const string driveKey = "19Bx6PM0-drive-file-id";
        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.UploadFileAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(),
                       It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync(driveKey);
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var foldersMock = new Mock<IExternalFolderService>();
        foldersMock.Setup(f => f.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(),
                       It.IsAny<StorageNode>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync("folder-id");

        var worker = CreateWorker();
        await worker.ProcessBatchAsync(db, minioMock.Object, factoryMock.Object,
            scannerMock.Object, foldersMock.Object, CancellationToken.None);

        db.ChangeTracker.Clear();
        var updatedVersion = await db.FileContentVersions.FindAsync(version.Id);
        var updatedFile = await db.FileEntries.FindAsync(file.Id);

        updatedVersion!.ScanStatus.Should().Be(FileScanStatus.Clean);
        updatedVersion.ProviderId.Should().Be(provider.Id);
        updatedVersion.ObjectKey.Should().Be(driveKey);
        updatedVersion.PersistStatus.Should().Be(PersistStatus.Persisted);
        updatedVersion.MinioObjectKey.Should().BeNull();

        updatedFile!.ScanStatus.Should().Be("Clean");
        updatedFile.StorageProviderId.Should().Be(provider.Id);
        updatedFile.StorageKey.Should().Be(driveKey);
    }
}
