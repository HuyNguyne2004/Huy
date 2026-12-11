using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// B.6 / spec 5.5: permanent delete returns quota per chunk and deletes MinIO buffer.
/// </summary>
public sealed class PermanentDeleteChunkQuotaTests
{
    // ── helpers ──────────────────────────────────────────────────────────────

    private static QuotaAllocation MakeLeafAlloc(Infrastructure.Persistence.AppDbContext db, Guid tenantId, long granted, long used)
    {
        var id = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = id, TenantId = tenantId, RootAllocationId = id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = Guid.NewGuid(),
            StorageProviderId = Guid.NewGuid(),
            GrantedBytes = granted, UsedBytes = used
        };
        db.QuotaAllocations.Add(alloc);
        return alloc;
    }

    // ── Test 1: DeleteMinioObjectAsync does NOT release quota (C7 fix) ──────
    // Quota release is now owned by FileMutationService.ChangeLifecycleAsync to avoid double-release.

    [Fact]
    public async Task DeleteMinioObject_DoesNotReleaseQuota()
    {
        const long gb = 1_073_741_824L;
        const long mb300 = 300 * 1_048_576L;

        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        var alloc1 = MakeLeafAlloc(db, tenantId, granted: 2 * gb, used: gb);
        var alloc2 = MakeLeafAlloc(db, tenantId, granted: gb, used: mb300);

        var version = new FileContentVersion
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            Hash = "h1", ObjectKey = "minio/key1",
            ContentType = "application/zip", SizeBytes = gb + mb300,
            PersistStatus = PersistStatus.Staging,
            ScanStatus = FileScanStatus.Clean,
            MinioObjectKey = null // already distributed — no MinIO to clean
        };
        db.FileContentVersions.Add(version);

        db.FileChunks.Add(new FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = version.Id,
            SequenceNumber = 0, Offset = 0, SizeBytes = gb,
            ObjectKey = "drive/chunk0", StorageProviderId = alloc1.StorageProviderId,
            AllocationId = alloc1.Id, Status = ChunkStatus.OnDrive
        });
        db.FileChunks.Add(new FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = version.Id,
            SequenceNumber = 1, Offset = gb, SizeBytes = mb300,
            ObjectKey = "drive/chunk1", StorageProviderId = alloc2.StorageProviderId,
            AllocationId = alloc2.Id, Status = ChunkStatus.OnDrive
        });
        await db.SaveChangesAsync();

        var minio = Mock.Of<IMinioBufferService>();

        // C7: DeleteMinioObjectAsync must NOT release quota (to avoid double-release with ChangeLifecycleAsync).
        await PermanentDeleteFileCommandHandler.DeleteMinioObjectAsync(
            fileId, db, minio, NullLogger.Instance, CancellationToken.None);

        var a1 = db.QuotaAllocations.Find(alloc1.Id)!;
        var a2 = db.QuotaAllocations.Find(alloc2.Id)!;
        a1.UsedBytes.Should().Be(gb); // unchanged — quota released by ChangeLifecycleAsync, not here
        a2.UsedBytes.Should().Be(mb300); // unchanged
    }

    // ── Test 2: staging version deletes MinIO object ──────────────────────

    [Fact]
    public async Task Delete_StagingFile_MinioDeleted()
    {
        const string minioKey = "staging/abc123";

        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        var alloc = MakeLeafAlloc(db, tenantId, granted: 1_000_000, used: 10_000);

        var version = new FileContentVersion
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            Hash = "h2", ObjectKey = minioKey,
            ContentType = "application/zip", SizeBytes = 10_000,
            PersistStatus = PersistStatus.Staging,
            ScanStatus = FileScanStatus.Pending,
            MinioObjectKey = minioKey
        };
        db.FileContentVersions.Add(version);

        db.FileChunks.Add(new FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = version.Id,
            SequenceNumber = 0, Offset = 0, SizeBytes = 10_000,
            ObjectKey = string.Empty, StorageProviderId = null, // still in MinIO
            AllocationId = alloc.Id, Status = ChunkStatus.Pending
        });
        await db.SaveChangesAsync();

        var minioMock = new Mock<IMinioBufferService>();
        minioMock.Setup(m => m.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await PermanentDeleteFileCommandHandler.DeleteMinioObjectAsync(
            fileId, db, minioMock.Object, NullLogger.Instance, CancellationToken.None);

        minioMock.Verify(m => m.DeleteAsync(minioKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Test 3: purge tra quota cho MOI allocation cua file nhieu chunk ─────

    [Fact]
    public async Task ReleaseAsync_MultiChunkFile_ReleasesEveryAllocation()
    {
        // FileEntry.QuotaAllocationId chi tro toi allocation cua chunk dau. Release theo mot
        // allocation duy nhat se bi kep ve 0 va bo ket phan tren allocation thu hai.
        const long chunk0 = 1_621_350_155L;
        const long chunk1 = 1_063_004_531L;

        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        var alloc1 = MakeLeafAlloc(db, tenantId, granted: chunk0, used: chunk0);
        var alloc2 = MakeLeafAlloc(db, tenantId, granted: 1_599_875_317L, used: chunk1);

        var version = new FileContentVersion
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            DocumentVersion = 1,
            Hash = "h3", ObjectKey = "minio/key3",
            ContentType = "application/zip", SizeBytes = chunk0 + chunk1,
            PersistStatus = PersistStatus.Staging,
            ScanStatus = FileScanStatus.TooLargeToScan,
            MinioObjectKey = "minio/key3"
        };
        db.FileContentVersions.Add(version);

        db.FileChunks.Add(new FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = version.Id,
            SequenceNumber = 0, Offset = 0, SizeBytes = chunk0,
            ObjectKey = "minio/key3", StorageProviderId = null,
            AllocationId = alloc1.Id, Status = ChunkStatus.Pending
        });
        db.FileChunks.Add(new FileChunk
        {
            Id = Guid.NewGuid(), FileContentVersionId = version.Id,
            SequenceNumber = 1, Offset = chunk0, SizeBytes = chunk1,
            ObjectKey = "minio/key3", StorageProviderId = null,
            AllocationId = alloc2.Id, Status = ChunkStatus.Pending
        });

        var file = new FileEntry
        {
            Id = fileId, TenantId = tenantId, Name = "test-2.5gb.bin",
            DocumentVersion = 1, SizeBytes = chunk0 + chunk1,
            OwnerId = alloc1.OwnerId, StorageKey = "minio/key3",
            QuotaAllocationId = alloc1.Id, // chi chunk dau
            ContentType = "application/zip", Hash = "h3"
        };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();

        await new Infrastructure.Persistence.MySqlQuotaReleaseWriter(db)
            .ReleaseAsync(file, CancellationToken.None);

        db.QuotaAllocations.Find(alloc1.Id)!.UsedBytes.Should().Be(0);
        db.QuotaAllocations.Find(alloc2.Id)!.UsedBytes.Should().Be(0);
    }
}
