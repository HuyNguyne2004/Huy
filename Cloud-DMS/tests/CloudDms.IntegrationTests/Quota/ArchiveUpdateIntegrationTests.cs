using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CloudDms.IntegrationTests.Quota;

// Real MySQL transactions/locks; object IO, scanner and identity are deterministic doubles.
[Collection("Multipart recovery quota MySQL")]
public sealed class ArchiveUpdateIntegrationTests(MySqlFixture mysql)
{
    private async Task<(Guid File, Guid Actor, Guid Tenant, Guid Provider, Guid Allocation)> Seed(bool exhaustUserQuota)
    {
        await using var db = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "Archive update", Guid.NewGuid().ToString("N")[..8], 100000) { StorageUsedBytes = 100 };
        var actor = new User(tenant.Id, null, $"{Guid.NewGuid():N}@test.example", "Test", "User", null);
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Archive test", Type = StorageProviderType.GoogleDrive,
            IsActive = true, TotalCapacityBytes = 1000000, UsedCapacityBytes = 100, StagingUsedBytes = 20000 };
        var root = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenant.Id, StorageProviderId = provider.Id, GrantedBytes = 100000, UsedBytes = 100 };
        var leaf = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User,
            OwnerId = actor.Id, StorageProviderId = provider.Id, GrantedBytes = 100000, UsedBytes = 100,
            ParentAllocationId = root.Id, RootAllocationId = root.Id };
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = actor.Id, DriveOwnerId = actor.Id,
            DriveKind = DriveKind.Personal, Name = "Folder", ArchiveKind = "folder", OriginalSizeBytes = 1,
            StorageKey = "old", SizeBytes = 100, StorageProviderId = provider.Id, QuotaAllocationId = leaf.Id };
        db.AddRange(tenant, actor, provider, root, leaf, file);
        db.UserStorageQuotas.Add(new UserStorageQuota { UserId = actor.Id, QuotaBytes = exhaustUserQuota ? 100 : 100000, UsedBytes = 100 });
        db.FileContentVersions.Add(new FileContentVersion { FileId = file.Id, TenantId = tenant.Id, DocumentVersion = 1,
            ObjectKey = "old", SizeBytes = 100, ProviderId = provider.Id, ScanStatus = FileScanStatus.Clean });
        db.ArchiveMembers.Add(new ArchiveMember { PackageFileId = file.Id, TenantId = tenant.Id, Path = "Folder", Name = "Folder", IsDirectory = true });
        await db.SaveChangesAsync(); return (file.Id, actor.Id, tenant.Id, provider.Id, leaf.Id);
    }

    private static ArchiveUpdateService Service(AppDbContext db, ArchiveUpdateOperation job, Func<Task>? uploadBarrier = null)
    {
        var access = new Mock<IFileAccessService>();
        access.Setup(x => x.CheckAsync(It.IsAny<FileAccessContext>(), job.FileId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new FileAccessGrant(job.FileId, db.FileEntries.AsNoTracking().Single(x => x.Id == job.FileId).DocumentVersion, 1,
                new("gen", PermissionNames.FileUpdate, job.SessionId, 1, 1, Array.Empty<ScopeVersionStamp>(), new("file", job.FileId), 1)));
        var snapshots = new Mock<IAccessSnapshotStore>(); var now = DateTimeOffset.UtcNow;
        snapshots.Setup(x => x.ReadAsync(It.IsAny<ActorIdentity>(), It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessEvaluationInput(new(job.ActorId, job.TenantId, null, true, 1, new HashSet<string> { "Employee" },
                    new HashSet<string> { PermissionNames.FileUpload }), new(job.SessionId, job.ActorId, true, now.AddHours(1), 1, true), null,
                Array.Empty<ShareGrant>(), new[] { new ScopeAccessSnapshot("tenant", 1, false, true) }, true, now, "gen", new("tenant", job.TenantId))
                { Identity = new(true, true, 1) });
        var storage = new Mock<IStorageService>(); storage.As<IRangeObjectStorage>();
        storage.As<IIntentObjectStorage>().Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>())).Returns(async () => { if (uploadBarrier is not null) await uploadBarrier(); return Guid.NewGuid().ToString(); });
        var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(storage.Object);
        var writer = new Mock<IZipPackageUpdater>();
        writer.Setup(x => x.MergeAsync(It.IsAny<IRangeObjectStorage>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<IReadOnlyList<ArchiveManifestItem>>(),
            It.IsAny<string>(), It.IsAny<long>(), It.IsAny<IReadOnlyList<ArchiveManifestItem>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new BuiltArchive(new MemoryStream(new byte[200]), new[] { new ArchiveManifestItem("Folder", "", "Folder", true, 0),
                new ArchiveManifestItem("Folder/new.txt", "Folder", "new.txt", false, 3) }));
        var scanner = new Mock<IVirusScannerService>(); scanner.Setup(x => x.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>())).ReturnsAsync(VirusScanResult.Clean());
        return new(db, access.Object, snapshots.Object, new(), factory.Object, writer.Object, scanner.Object, new UploadQuota(db),
            Mock.Of<IExternalFolderService>(), Mock.Of<IQuotaPlacementService>(), Options.Create(new LargeUploadOptions()), Mock.Of<IArchiveStagingLease>());
    }

    private static ArchiveUpdateOperation Job((Guid File, Guid Actor, Guid Tenant, Guid Provider, Guid Allocation) seed) =>
        new() { TenantId = seed.Tenant, ActorId = seed.Actor, SessionId = Guid.NewGuid(), FileId = seed.File, ExpectedVersion = 1,
            ProviderId = seed.Provider, AllocationId = seed.Allocation, DriveOwnerId = seed.Actor, KeyHash = Guid.NewGuid().ToString("N"),
            PayloadHash = "test", TargetPath = "Folder", Status = "Running", LeaseId = Guid.NewGuid(), LeasedUntil = DateTimeOffset.UtcNow.AddHours(1),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(1), AdditionKey = "added", AdditionSize = 10, ReservedBytes = 10000 };

    [Fact]
    public async Task LateQuotaFailureRollsBackEveryCounterAndPublication()
    {
        var seed = await Seed(true); await using var db = mysql.CreateDbContext(enableRetryOnFailure: true);
        var job = Job(seed); db.ArchiveUpdateOperations.Add(job); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UploadQuotaExceededException>(() => Service(db, job).ProcessAsync(job.Id, job.LeaseId!.Value, default));
        await using var check = mysql.CreateDbContext();
        Assert.Equal("old", (await check.FileEntries.SingleAsync(x => x.Id == seed.File)).StorageKey);
        Assert.Equal(100, (await check.QuotaAllocations.SingleAsync(x => x.Id == seed.Allocation)).UsedBytes);
        Assert.Equal(100, (await check.Tenants.SingleAsync(x => x.Id == seed.Tenant)).StorageUsedBytes);
        Assert.Single(await check.FileContentVersions.Where(x => x.FileId == seed.File).ToArrayAsync());
        Assert.Empty(await check.DocumentOutboxMessages.Where(x => x.FileId == seed.File).ToArrayAsync());
        Assert.Equal(20000, (await check.StorageProviders.SingleAsync(x => x.Id == seed.Provider)).StagingUsedBytes);
    }

    [Fact]
    public async Task ConcurrentUpdatesPublishOnceAndChargeDeltaOnce()
    {
        var seed = await Seed(false); await using var first = mysql.CreateDbContext(enableRetryOnFailure: true);
        await using var second = mysql.CreateDbContext(enableRetryOnFailure: true);
        var a = Job(seed); var b = Job(seed); first.ArchiveUpdateOperations.Add(a); second.ArchiveUpdateOperations.Add(b);
        await first.SaveChangesAsync(); await second.SaveChangesAsync();
        var arrived = 0; var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Wait() { if (Interlocked.Increment(ref arrived) == 2) barrier.TrySetResult(); await barrier.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        async Task<bool> Run(AppDbContext db, ArchiveUpdateOperation job)
        {
            try { await Service(db, job, Wait).ProcessAsync(job.Id, job.LeaseId!.Value, default); return true; }
            catch (ArchiveUpdateConflictException) { return false; }
        }
        var results = await Task.WhenAll(Run(first, a), Run(second, b)); Assert.Single(results, x => x);
        await using var check = mysql.CreateDbContext();
        Assert.Equal(2, (await check.FileEntries.SingleAsync(x => x.Id == seed.File)).DocumentVersion);
        Assert.Equal(200, (await check.QuotaAllocations.SingleAsync(x => x.Id == seed.Allocation)).UsedBytes);
        Assert.Equal(200, (await check.Tenants.SingleAsync(x => x.Id == seed.Tenant)).StorageUsedBytes);
        Assert.Equal(2, await check.FileContentVersions.CountAsync(x => x.FileId == seed.File));
        Assert.Equal(1, await check.ArchiveUpdateOperations.CountAsync(x => x.FileId == seed.File && x.Status == "Completed"));
        Assert.Single(await check.DocumentOutboxMessages.Where(x => x.FileId == seed.File).ToArrayAsync());
    }
}
