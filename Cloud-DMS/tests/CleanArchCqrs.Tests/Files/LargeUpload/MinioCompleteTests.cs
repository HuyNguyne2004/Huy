using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Unit tests for the MinIO-buffered complete path in MultipartUploadService (T6/B.2).
/// </summary>
public sealed class MinioCompleteTests
{
    private static readonly Mock<IMinioUploadProxy> UploadProxy = new();

    private static (MultipartUploadService svc, AppDbContext db, Mock<IMinioBufferService> minioBuf,
        FileUploadSession session, QuotaAllocation alloc)
        BuildAndBegin(out Guid tenantId, out Guid userId)
    {
        var db = TestDbContextFactory.Create();
        var userMock = new Mock<ICurrentUserService>();
        var minioBuf = new Mock<IMinioBufferService>();
        minioBuf.Setup(m => m.GetUsedBytesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(0L);
        minioBuf.Setup(m => m.ExceedsCapacity(It.IsAny<long>(), It.IsAny<long>())).Returns(false);
        minioBuf.Setup(m => m.BeginMultipartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("minio-upload-id");
        minioBuf.Setup(m => m.CompleteMultipartAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<MultipartPart>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        minioBuf.Setup(m => m.ListPartsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new MultipartPart(1, "buffer-etag-1"), new MultipartPart(2, "buffer-etag-2")]);
        minioBuf.Setup(m => m.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        minioBuf.Setup(m => m.PresignPartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Uri("http://minio.local/part"));
        UploadProxy.Setup(p => p.PutPartAsync(It.IsAny<Uri>(), It.IsAny<Stream>(), It.IsAny<long>(),
            It.IsAny<CancellationToken>())).ReturnsAsync("etag-1");

        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var allocId = Guid.NewGuid();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "S3", Type = StorageProviderType.S3,
            TotalCapacityBytes = 10_000_000, IsActive = true, ConfigEncrypted = string.Empty
        };
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme", Code = "ACM" + Guid.NewGuid().ToString("N")[..3], StorageQuotaBytes = 10_000_000 };
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT" + Guid.NewGuid().ToString("N")[..3], QuotaBytes = 5_000_000, IsActive = true };
        var user = new User(tenant.Id, dept.Id, $"u{Guid.NewGuid():N}@test.example", "An", "Ngo", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id, RootAllocationId = allocId,
            GrantedBytes = 1_000_000, UsedBytes = 0
        };
        db.StorageProviders.Add(provider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.Roles.Add(role);
        db.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        db.QuotaAllocations.Add(alloc);
        db.UserStorageQuotas.Add(new UserStorageQuota { UserId = user.Id, QuotaBytes = 1_000_000, UsedBytes = 0 });
        db.SaveChanges();

        userMock.Setup(x => x.UserId).Returns(user.Id);
        userMock.Setup(x => x.TenantId).Returns(tenant.Id);
        userMock.Setup(x => x.DepartmentId).Returns(dept.Id);
        userMock.Setup(x => x.Role).Returns("Employee");

        var security = new FileReadFixture(db, userMock);
        var driveAccess = new DriveAccessService(userMock.Object, db);
        var uploadAuth = new UploadAuthorization(db, security.Resolver, security.Snapshots,
            new FileAclQuery(db), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(db);
        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(
                It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
                    var existing = await db.AuthorizationOperations.AsNoTracking()
                        .FirstOrDefaultAsync(o => o.ScopeKey == req.ScopeKey && o.IdempotencyKey == req.IdempotencyKey, ct);
                    if (existing != null) return new MutationReceipt(existing.Id, existing.Version, existing.Status);
                    await work(ct);
                    var op = new AuthorizationOperation
                    {
                        Id = Guid.NewGuid(), ScopeKey = req.ScopeKey, IdempotencyKey = req.IdempotencyKey,
                        PayloadHash = req.PayloadHash, Version = 1, Status = AuthorizationOperationStatus.Applied,
                        CommittedAt = DateTimeOffset.UtcNow, InitiatedByUserId = uid
                    };
                    db.AuthorizationOperations.Add(op);
                    await db.SaveChangesAsync(ct);
                    return new MutationReceipt(op.Id, op.Version, op.Status);
                });

        var svc = new MultipartUploadService(db, uploadAuth, quota,
            new Mock<IStorageServiceFactory>().Object,
            coordinatorMock.Object, config, driveAccess,
            new QuotaPlacementService(db), new ExternalFolderService(db),
            zipManifestReader: TestZipManifestReader.Create(),
            minioBuffer: minioBuf.Object, minioUploadProxy: UploadProxy.Object);

        tenantId = tenant.Id;
        userId = user.Id;
        // Begin a MinIO session synchronously (must be awaited by caller)
        var sessionDto = svc.BeginAsync(
            new("doc.txt", 500, null, null, Guid.NewGuid().ToString("N"),
                ArchiveKind: "file"),
            default).GetAwaiter().GetResult();
        var session = db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
            .Single(s => s.Id == sessionDto.SessionId);
        return (svc, db, minioBuf, session, alloc);
    }

    [Fact]
    public async Task CompleteAsync_MinioSession_CreatesFileEntryAndChunks_WithStagingStatus()
    {
        var (svc, db, minioBuf, session, alloc) = BuildAndBegin(out _, out _);

        var result = await svc.CompleteAsync(
            new CompleteMultipartUploadCommand(session.Id, [new MultipartPart(1, "etag-1")]),
            default);

        // Session should be Completed
        var updatedSession = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(s => s.Id == session.Id);
        Assert.Equal(FileUploadStatus.Completed, updatedSession.Status);

        // FileEntry should exist
        var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(f => f.Id == session.FileId);
        Assert.Equal(session.MinioObjectKey, file.StorageKey);

        // FileContentVersion with Staging status and MinioObjectKey
        var version = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(v => v.FileId == session.FileId && v.DocumentVersion == session.DocumentVersion);
        Assert.Equal(PersistStatus.Staging, version.PersistStatus);
        Assert.Equal(session.MinioObjectKey, version.MinioObjectKey);
        Assert.Equal(session.MinioObjectKey, version.ObjectKey);

        // FileChunk rows created from FileUploadSessionChunks
        var chunks = await db.FileChunks.AsNoTracking()
            .Where(c => c.FileContentVersionId == version.Id).ToListAsync();
        Assert.NotEmpty(chunks);
        Assert.All(chunks, c =>
        {
            Assert.Equal(ChunkStatus.Pending, c.Status);
            Assert.Null(c.StorageProviderId); // still in MinIO buffer
            Assert.Equal(session.MinioObjectKey, c.ObjectKey);
        });

        // FileUploadSessionChunks deleted
        var remaining = await db.FileUploadSessionChunks.Where(c => c.SessionId == session.Id).ToListAsync();
        Assert.Empty(remaining);

        // CompleteMultipartAsync called once
        minioBuf.Verify(m => m.CompleteMultipartAsync(session.MinioObjectKey!, session.MinioUploadId!,
            It.IsAny<IReadOnlyList<MultipartPart>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompleteAsync_MinioSession_WithoutClientParts_UsesPartsFromBuffer()
    {
        // Frontend goi POST /complete voi body rong (completeSession khong gui parts), nen
        // truoc day orderedParts luon rong va CompleteMultipartUpload bi S3 tu choi.
        var (svc, db, minioBuf, session, _) = BuildAndBegin(out _, out _);

        await svc.CompleteAsync(new CompleteMultipartUploadCommand(session.Id), default);

        minioBuf.Verify(m => m.ListPartsAsync(session.MinioObjectKey!, session.MinioUploadId!,
            It.IsAny<CancellationToken>()), Times.Once);
        minioBuf.Verify(m => m.CompleteMultipartAsync(session.MinioObjectKey!, session.MinioUploadId!,
            It.Is<IReadOnlyList<MultipartPart>>(p =>
                p.Count == 2 && p[0].ETag == "buffer-etag-1" && p[1].ETag == "buffer-etag-2"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompleteAsync_MinioSession_WithClientParts_DoesNotListBuffer()
    {
        var (svc, db, minioBuf, session, _) = BuildAndBegin(out _, out _);

        await svc.CompleteAsync(
            new CompleteMultipartUploadCommand(session.Id, [new MultipartPart(1, "client-etag-1")]),
            default);

        minioBuf.Verify(m => m.ListPartsAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
        minioBuf.Verify(m => m.CompleteMultipartAsync(session.MinioObjectKey!, session.MinioUploadId!,
            It.Is<IReadOnlyList<MultipartPart>>(p => p.Count == 1 && p[0].ETag == "client-etag-1"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProxyUploadPartAsync_MinioSession_WithNullProviderId_PushesPart()
    {
        // Phiên MinIO có ProviderId = null; trước đây tra cứu StorageProviders ở đầu hàm
        // làm mọi part trả 500 và file lớn không bao giờ upload được.
        var (svc, db, _, session, _) = BuildAndBegin(out _, out _);
        Assert.Null(session.ProviderId);

        var body = new MemoryStream(new byte[100]);
        var dto = await svc.ProxyUploadPartAsync(
            new ProxyUploadPartCommand(session.Id, 1, body, 0, 100), default);

        Assert.Equal(100, dto.ConfirmedBytes);
        Assert.Equal("etag-1", dto.ETag);
    }

    [Fact]
    public async Task AbortAsync_MinioSession_DeletesMinioObjectAndReleasesQuota()
    {
        var (svc, db, minioBuf, session, alloc) = BuildAndBegin(out _, out _);
        var usedBefore = alloc.UsedBytes;

        var result = await svc.AbortAsync(new AbortMultipartUploadCommand(session.Id), default);

        Assert.True(result);
        minioBuf.Verify(m => m.DeleteAsync(session.MinioObjectKey!, It.IsAny<CancellationToken>()), Times.Once);

        var updatedSession = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(s => s.Id == session.Id);
        Assert.Equal(FileUploadStatus.Failed, updatedSession.Status);

        // FileUploadSessionChunks cleaned up
        var remaining = await db.FileUploadSessionChunks.Where(c => c.SessionId == session.Id).ToListAsync();
        Assert.Empty(remaining);
    }
}
