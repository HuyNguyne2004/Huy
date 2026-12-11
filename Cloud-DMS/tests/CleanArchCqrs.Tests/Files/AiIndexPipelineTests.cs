using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using System.IO.Compression;
using System.Security.Cryptography;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Unit test cho AiIndexPipeline: kiểm điều kiện trước, toàn vẹn nội dung, phân luồng archive.
/// Scenario 10, 13, 12, INV-2, NFR-PERF-02 theo TASKS.md§T002.
/// EF in-memory không hỗ trợ ExecuteUpdateAsync → test dừng sau điểm trích văn bản (chấp nhận được).
/// </summary>
public sealed class AiIndexPipelineTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private static AppDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
            Mock.Of<IDateTimeProvider>());

    private static byte[] MakeBytes(int length) =>
        Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>Tạo FileEntry + FileContentVersion với MinioObjectKey cho file MinIO.</summary>
    private static (FileEntry File, FileContentVersion Version) MakeMinioFile(
        AppDbContext db, Guid tenantId, Guid fileId, byte[] content,
        string? archiveKind = null, string? hashOverride = null)
    {
        var file = new FileEntry
        {
            Id = fileId, TenantId = tenantId, Name = "test.txt",
            DocumentVersion = 1, Lifecycle = FileLifecycle.Active,
            ScanStatus = "Clean", StorageKey = "minio-key",
            ArchiveKind = archiveKind, OwnerId = Guid.NewGuid()
        };
        var version = new FileContentVersion
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            DocumentVersion = 1, ScanStatus = FileScanStatus.Clean,
            SizeBytes = content.Length, Hash = hashOverride ?? Sha256Hex(content),
            MinioObjectKey = "minio-key", ObjectKey = "minio-key"
        };
        db.FileEntries.Add(file);
        db.FileContentVersions.Add(version);
        db.SaveChanges();
        return (file, version);
    }

    /// <summary>Dựng pipeline với MinIO mock trả về stream, extractor mock, giới hạn tùy chỉnh.</summary>
    private static (AiIndexPipeline Pipeline, Mock<IMinioBufferService> MinioMock) BuildPipeline(
        AppDbContext db, Mock<IFileTextExtractor>? extractor = null, long maxFileBytes = 26_214_400)
    {
        var minioMock = new Mock<IMinioBufferService>();
        var extractorMock = extractor ?? new Mock<IFileTextExtractor>();
        var aiConfig = new Mock<IAiChatContextConfig>();
        aiConfig.Setup(c => c.MaxFileBytes).Returns(maxFileBytes);

        var opts = Options.Create(new DocumentIndexOptions
        {
            ClamAvCoverageConfirmed = true,
            MaxScanBytes = 100 * 1024 * 1024,
            ModelVersion = EmbeddingOptions.PinnedModel,
            TokenizerEndpoint = "http://localhost:8080/"
        });

        var resolver = new AiContentSourceResolver(
            db, minioMock.Object,
            new Mock<IChunkAggregateReaderFactory>().Object,
            new Mock<IStorageServiceFactory>().Object);

        var processor = new DocumentIndexProcessor(
            db, new Mock<IStorageServiceFactory>().Object,
            new Mock<IVirusScannerService>().Object, extractorMock.Object,
            new Mock<ITextChunker>().Object, new Mock<IDocumentIndexSink>().Object,
            new Mock<IAuthorizationMutationCoordinator>().Object,
            new UploadQuota(db), opts, new Mock<IServiceProvider>().Object);

        return (new AiIndexPipeline(db, resolver, extractorMock.Object, aiConfig.Object, processor), minioMock);
    }

    private static DocumentOutboxMessage MakeMessage(Guid tenantId, Guid fileId, Guid? id = null) =>
        new() { Id = id ?? Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            EventType = "DocumentAiIndexRequested", DocumentVersion = 1 };

    // ── Scenario 10: file quá lớn → trả về ngay, không mở stream ────────────

    [Fact]
    public async Task RunAsync_FileTooLarge_ReturnsWithoutOpeningStream()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(100);
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content);

        var (pipeline, minioMock) = BuildPipeline(db, maxFileBytes: 50); // limit < content
        await pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default);

        minioMock.Verify(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── INV-2: pipeline không ghi trạng thái file ────────────────────────────

    [Fact]
    public async Task RunAsync_FileTooLarge_DoesNotModifyFileEntry()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(100);
        var (file, _) = MakeMinioFile(db, tenantId, fileId, content);
        var scanBefore = file.ScanStatus; var hashBefore = file.Hash;
        var ctBefore = file.ContentType; var akBefore = file.ArchiveKind;

        var (pipeline, _) = BuildPipeline(db, maxFileBytes: 50);
        await pipeline.RunAsync(file, new FileContentVersion
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FileId = fileId,
            DocumentVersion = 1, ScanStatus = FileScanStatus.Clean,
            SizeBytes = 100, Hash = "x", MinioObjectKey = "k", ObjectKey = "k"
        }, MakeMessage(tenantId, fileId), Guid.NewGuid(), default);

        db.ChangeTracker.Clear();
        var after = await db.FileEntries.FindAsync(file.Id);
        Assert.Equal(scanBefore, after!.ScanStatus);
        Assert.Equal(hashBefore, after.Hash);
        Assert.Equal(ctBefore, after.ContentType);
        Assert.Equal(akBefore, after.ArchiveKind);
    }

    // ── ScanStatus không phải Clean → trả về ngay ────────────────────────────

    [Fact]
    public async Task RunAsync_ScanStatusPending_ReturnsWithoutOpeningStream()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(10);
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content);
        version.ScanStatus = FileScanStatus.Pending;

        var (pipeline, minioMock) = BuildPipeline(db);
        await pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default);

        minioMock.Verify(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Hash sai → AI_CONTENT_INTEGRITY_FAILED ───────────────────────────────

    [Fact]
    public async Task RunAsync_WrongHash_ThrowsIntegrityFailed()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(50);
        // Lưu với hash sai; MinIO trả đúng content nhưng hash sẽ không khớp
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content, hashOverride: "00deadbeef112233");

        var (pipeline, minioMock) = BuildPipeline(db);
        minioMock.Setup(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default));
        Assert.Equal("AI_CONTENT_INTEGRITY_FAILED", ex.Message);
    }

    // ── Kích thước sai → AI_CONTENT_INTEGRITY_FAILED ─────────────────────────

    [Fact]
    public async Task RunAsync_WrongByteCount_ThrowsIntegrityFailed()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(50);
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content);
        version.SizeBytes = 999; // kích thước không khớp

        var (pipeline, minioMock) = BuildPipeline(db);
        minioMock.Setup(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default));
        Assert.Equal("AI_CONTENT_INTEGRITY_FAILED", ex.Message);
    }

    // ── Scenario 13: ZIP hỏng → ARCHIVE_INVALID ──────────────────────────────

    [Fact]
    public async Task RunAsync_CorruptZip_ThrowsArchiveInvalid()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        // Dữ liệu không phải ZIP hợp lệ nhưng bắt đầu bằng local file header magic
        var content = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0xFF, 0xFE, 0xAA, 0xBB };
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content, archiveKind: "zip");

        var (pipeline, minioMock) = BuildPipeline(db);
        minioMock.Setup(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default));
        Assert.Equal("ARCHIVE_INVALID", ex.Message);
    }

    // ── Scenario 12: ZIP hợp lệ → đường dẫn trích archive ───────────────────

    [Fact]
    public async Task RunAsync_ValidZip_CallsExtractorForMembers()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();

        // Tạo ZIP hợp lệ trong memory
        var zipMs = new MemoryStream();
        using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = zip.CreateEntry("doc.txt");
            await using var w = new StreamWriter(e.Open());
            await w.WriteAsync("Nội dung văn bản");
        }
        var content = zipMs.ToArray();
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content, archiveKind: "zip");

        var extractorMock = new Mock<IFileTextExtractor>();
        extractorMock.Setup(e => e.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TextExtractionResult("text/plain",
                [new TextSection("Nội dung văn bản", null)], false, null));

        var (pipeline, minioMock) = BuildPipeline(db, extractorMock);
        minioMock.Setup(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));

        // Thêm outbox message để lease check qua (EF in-memory không hỗ trợ ExecuteUpdateAsync
        // sau điểm này — chấp nhận exception để xác nhận extractor đã được gọi)
        var leaseId = Guid.NewGuid();
        var owner = Guid.NewGuid();
        db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
        {
            Id = leaseId, TenantId = tenantId, FileId = fileId,
            EventType = "DocumentAiIndexRequested", DocumentVersion = 1,
            Status = DocumentOutboxStatus.Processing, LeaseOwnerId = owner,
            LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5), AttemptCount = 1
        });
        db.SaveChanges();

        try
        {
            await pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId, leaseId), owner, default);
        }
        catch { /* EF in-memory giới hạn — quan tâm đến verify bên dưới */ }

        // Extractor phải được gọi với thành viên "doc.txt" (xác nhận đường dẫn archive)
        extractorMock.Verify(e => e.ExtractAsync(
            It.IsAny<Stream>(), "doc.txt", It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    // ── NFR-PERF-02: stream mở đúng một lần ─────────────────────────────────

    [Fact]
    public async Task RunAsync_MinioFile_OpensStreamExactlyOnce()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(10);
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content);
        version.SizeBytes = 999; // ép lỗi integrity sau khi stream đã mở

        var (pipeline, minioMock) = BuildPipeline(db);
        minioMock.Setup(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));

        try { await pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default); }
        catch { }

        // MinIO mở đúng một lần (NFR-PERF-02)
        minioMock.Verify(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── CONTENT_SOURCE_UNAVAILABLE khi TenantId không khớp ───────────────────

    [Fact]
    public async Task RunAsync_TenantMismatch_ThrowsContentSourceUnavailable()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(10);
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content);
        version.TenantId = Guid.NewGuid(); // TenantId khác

        var (pipeline, _) = BuildPipeline(db);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId), Guid.NewGuid(), default));
        Assert.StartsWith("CONTENT_SOURCE_UNAVAILABLE", ex.Message);
    }

    // ── Hash rỗng → bỏ qua kiểm hash (chỉ kiểm kích thước) ─────────────────

    [Fact]
    public async Task RunAsync_EmptyHash_SkipsHashCheck_OnlyChecksSize()
    {
        using var db = CreateDb();
        var tenantId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var content = MakeBytes(20);
        // Hash rỗng → không kiểm hash; nhưng SizeBytes phải đúng
        var (file, version) = MakeMinioFile(db, tenantId, fileId, content, hashOverride: "");

        var (pipeline, minioMock) = BuildPipeline(db);
        minioMock.Setup(m => m.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));

        // Chạy đến điểm extraction (EF in-memory sẽ hạn chế ở pipeline stage)
        // Mục đích: không throw AI_CONTENT_INTEGRITY_FAILED
        var leaseId = Guid.NewGuid(); var owner = Guid.NewGuid();
        db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
        {
            Id = leaseId, TenantId = tenantId, FileId = fileId,
            EventType = "DocumentAiIndexRequested", DocumentVersion = 1,
            Status = DocumentOutboxStatus.Processing, LeaseOwnerId = owner,
            LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5), AttemptCount = 1
        });
        db.SaveChanges();

        try { await pipeline.RunAsync(file, version, MakeMessage(tenantId, fileId, leaseId), owner, default); }
        catch (InvalidOperationException ex) when (ex.Message == "AI_CONTENT_INTEGRITY_FAILED")
        {
            Assert.Fail("Không được throw AI_CONTENT_INTEGRITY_FAILED khi hash rỗng");
        }
        catch { /* EF in-memory giới hạn — OK */ }
    }
}
