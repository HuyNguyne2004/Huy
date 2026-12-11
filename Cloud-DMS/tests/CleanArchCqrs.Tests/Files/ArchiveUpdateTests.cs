using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Archives;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Tests.Files;

public sealed class ArchiveUpdateTests
{
    internal sealed class Storage : IRangeObjectStorage, IIntentObjectStorage
    {
        public Dictionary<string, byte[]> Objects { get; } = new();
        public Dictionary<Guid, List<string>> Intents { get; } = new();
        public int Reads;
        public Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Reads++;
            var bytes = Objects[key];
            Assert.False(offset == 0 && length == bytes.Length, "No full-object GET is used for a member.");
            return Task.FromResult<Stream>(new MemoryStream(bytes, checked((int)offset), checked((int)length), false));
        }
        public async Task<string> UploadForIntentAsync(Stream stream, Guid intentId, string contentType, string? parent, CancellationToken ct)
        {
            using var buffer = new MemoryStream(); await stream.CopyToAsync(buffer, ct);
            var key = Guid.NewGuid().ToString(); Objects[key] = buffer.ToArray();
            if (!Intents.ContainsKey(intentId)) Intents[intentId] = new();
            Intents[intentId].Add(key); return key;
        }
        public Task<IReadOnlyList<string>> FindIntentObjectsAsync(Guid id, string? parent, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(Intents.GetValueOrDefault(id, new()).Where(Objects.ContainsKey).ToArray());
    }

    private sealed class Fixture : IDisposable
    {
        public readonly AppDbContext Db = TestDbContextFactory.Create();
        public readonly Storage Bytes = new();
        public readonly Mock<IStorageService> Storage = new();
        public readonly Mock<IFileAccessService> Access = new();
        public readonly Mock<IVirusScannerService> Scanner = new();
        public readonly Mock<IQuotaPlacementService> Placement = new();
        public readonly Mock<IAccessSnapshotStore> Snapshots = new();
        public readonly FileAccessContext Context = new(new(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid());
        public FileEntry File = null!;
        public StorageProvider Provider = null!;
        public QuotaAllocation Allocation = null!;
        public ArchiveUpdateService Service = null!;
        public async Task Initialize(bool shared = false)
        {
            var tenant = new Tenant(Context.TenantId, "Test", Guid.NewGuid().ToString("N")[..8], 100_000_000);
            var department = new Department(Guid.NewGuid(), tenant.Id, "Department", "TEST") { QuotaBytes = 100_000_000, SharedQuotaBytes = 100_000_000 };
            var actor = new User(tenant.Id, department.Id, "test@example.test", "Test", "User", null) { Id = Context.Actor.UserId };
            Provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Test", Type = StorageProviderType.GoogleDrive, IsActive = true, TotalCapacityBytes = 1_000_000_000 };
            Allocation = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = shared ? department.Id : actor.Id,
                OwnerKind = shared ? QuotaOwnerKind.DepartmentShared : QuotaOwnerKind.User, StorageProviderId = Provider.Id, GrantedBytes = 100_000_000 };
            File = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = shared ? Guid.NewGuid() : actor.Id,
                DriveOwnerId = shared ? department.Id : actor.Id, DriveKind = shared ? DriveKind.DepartmentShared : DriveKind.Personal,
                DepartmentId = department.Id, Name = "Project", ArchiveKind = "folder", ContentType = "application/x-clouddms-folder",
                StorageKey = "old", StorageProviderId = Provider.Id, QuotaAllocationId = Allocation.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(7) };
            var initial = await new ZipPackageBuilder().BuildAsync(new[] { Source("Project/root.txt", "old"), Source("Project/Nested/root.txt", "nested old") }, new[] { "Project/Empty" }, false, default);
            await using (initial.Content) { using var buffer = new MemoryStream(); await initial.Content.CopyToAsync(buffer); Bytes.Objects["old"] = buffer.ToArray(); }
            File.SizeBytes = Bytes.Objects["old"].Length; File.OriginalSizeBytes = initial.Members.Sum(m => m.SizeBytes);
            Allocation.UsedBytes = File.SizeBytes; Provider.UsedCapacityBytes = File.SizeBytes;
            var rootAllocation = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = tenant.Id,
                OwnerKind = QuotaOwnerKind.Tenant, StorageProviderId = Provider.Id, GrantedBytes = 100_000_000, UsedBytes = File.SizeBytes };
            var departmentAllocation = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = department.Id,
                OwnerKind = QuotaOwnerKind.Department, StorageProviderId = Provider.Id, GrantedBytes = 100_000_000,
                UsedBytes = File.SizeBytes, ParentAllocationId = rootAllocation.Id, RootAllocationId = rootAllocation.Id };
            Allocation.ParentAllocationId = departmentAllocation.Id; Allocation.RootAllocationId = rootAllocation.Id;
            tenant.StorageUsedBytes = File.SizeBytes; department.UsedBytes = File.SizeBytes;
            department.SharedUsedBytes = shared ? File.SizeBytes : 0;
            Db.AddRange(tenant, department, actor, Provider, Allocation, File);
            Db.AddRange(rootAllocation, departmentAllocation);
            Db.UserStorageQuotas.Add(new UserStorageQuota { UserId = actor.Id, QuotaBytes = 100_000_000, UsedBytes = shared ? 0 : File.SizeBytes });
            if (shared)
            {
                var role = new Role(Guid.NewGuid(), "DepartmentAdmin", "Manager"); Db.Roles.Add(role);
                Db.UserRoles.Add(new UserRole(Guid.NewGuid(), actor.Id, role.Id));
            }
            Db.FileContentVersions.Add(new FileContentVersion { FileId = File.Id, TenantId = tenant.Id, DocumentVersion = 1,
                ObjectKey = "old", ProviderId = Provider.Id, SizeBytes = File.SizeBytes, ScanStatus = FileScanStatus.Clean });
            Db.ArchiveMembers.AddRange(initial.Members.Select(m => new ArchiveMember { PackageFileId = File.Id, TenantId = tenant.Id,
                Path = m.Path, ParentPath = m.ParentPath, Name = m.Name, IsDirectory = m.IsDirectory, SizeBytes = m.SizeBytes }));
            await Db.SaveChangesAsync();
            Access.Setup(x => x.CheckAsync(It.IsAny<FileAccessContext>(), File.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new FileAccessGrant(File.Id, Db.FileEntries.AsNoTracking().Single(x => x.Id == File.Id).DocumentVersion, 1, new("gen", PermissionNames.FileUpdate, Context.Actor.SessionId, 1, 1,
                    Array.Empty<ScopeVersionStamp>(), new("file", File.Id), 1)));
            var now = DateTimeOffset.UtcNow;
            Snapshots.Setup(x => x.ReadAsync(Context.Actor, It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>())).ReturnsAsync(new AccessEvaluationInput(
                new(actor.Id, tenant.Id, department.Id, true, 1, new HashSet<string> { shared ? "DepartmentAdmin" : "Employee" },
                    new HashSet<string> { PermissionNames.FileUpload, PermissionNames.FileUpdate }),
                new(Context.Actor.SessionId, actor.Id, true, now.AddHours(2), 1, true), null, Array.Empty<ShareGrant>(),
                new[] { new ScopeAccessSnapshot("tenant", 1, false, true) }, true, now, "gen", new("tenant", tenant.Id)) { Identity = new(true, true, 1) });
            Scanner.Setup(x => x.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>())).ReturnsAsync(VirusScanResult.Clean());
            Storage.As<IRangeObjectStorage>().Setup(x => x.OpenRangeAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .Returns((string key, long offset, long length, CancellationToken ct) => Bytes.OpenRangeAsync(key, offset, length, ct));
            Storage.As<IIntentObjectStorage>().Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns((Stream stream, Guid id, string type, string? parent, CancellationToken ct) => Bytes.UploadForIntentAsync(stream, id, type, parent, ct));
            Storage.As<IIntentObjectStorage>().Setup(x => x.FindIntentObjectsAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, string? parent, CancellationToken ct) => Bytes.FindIntentObjectsAsync(id, parent, ct));
            Storage.Setup(x => x.DeleteFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string key, CancellationToken _) => { Bytes.Objects.Remove(key); return true; });
            var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(Storage.Object);
            var folders = new Mock<IExternalFolderService>(); folders.Setup(x => x.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(), It.IsAny<StorageNode>(), It.IsAny<CancellationToken>())).ReturnsAsync("parent");
            Service = new(Db, Access.Object, Snapshots.Object, new(), factory.Object, new ZipPackageUpdater(new ZipRangeExtractor()),
                Scanner.Object, new UploadQuota(Db), folders.Object, Placement.Object, Options.Create(new LargeUploadOptions()), new TestStagingLease());
        }
        public Task<ArchiveUpdateStatus> Start(string path = "Project", string key = "key", string text = "new") =>
            Service.StartAsync(Context, File.Id, 1, path, "keepBoth", key, new[] { Source("added.txt", text) }, Array.Empty<string>(), default);
        public async Task<Guid> Claim(Guid id)
        {
            var job = await Db.ArchiveUpdateOperations.SingleAsync(x => x.Id == id);
            job.Status = "Running"; job.LeaseId = Guid.NewGuid(); job.LeasedUntil = DateTimeOffset.UtcNow.AddMinutes(2);
            await Db.SaveChangesAsync(); return job.LeaseId.Value;
        }
        public void Dispose() => Db.Dispose();
    }

    private sealed class TestStagingLease : IArchiveStagingLease
    {
        public Task<string> UploadAsync(Guid id, Guid lease, Func<CancellationToken, Task<string>> upload, CancellationToken ct) => upload(ct);
    }

    private static ArchiveSource Source(string path, string text) => new(path, () => new MemoryStream(Encoding.UTF8.GetBytes(text)), Encoding.UTF8.GetByteCount(text));

    [Theory]
    [InlineData(false, "Project")]
    [InlineData(false, "Project/Nested")]
    [InlineData(true, "Project/Nested")]
    public async Task PublishesCompleteVersionAndChargesOnlyCompressedDelta(bool shared, string path)
    {
        using var f = new Fixture(); await f.Initialize(shared);
        var oldSize = f.File.SizeBytes; var expiration = f.File.ExpiresAt; var owner = f.File.OwnerId;
        var started = await f.Start(path); Assert.Equal("Queued", started.Status);
        Assert.Equal("old", f.File.StorageKey); Assert.Equal(oldSize, f.Allocation.UsedBytes);
        await f.Service.ProcessAsync(started.Id, await f.Claim(started.Id), default);
        var current = await f.Db.FileEntries.AsNoTracking().SingleAsync();
        Assert.Equal(2, current.DocumentVersion); Assert.Equal(owner, current.OwnerId); Assert.Equal(expiration, current.ExpiresAt);
        using var zip = new ZipArchive(new MemoryStream(f.Bytes.Objects[current.StorageKey]));
        Assert.NotNull(zip.GetEntry(path + "/added.txt")); Assert.NotNull(zip.GetEntry("Project/Empty/"));
        using var reader = new StreamReader(zip.GetEntry("Project/Nested/root.txt")!.Open());
        Assert.Equal("nested old", await reader.ReadToEndAsync());
        Assert.All(await f.Db.QuotaAllocations.ToArrayAsync(), allocation => Assert.Equal(current.SizeBytes, allocation.UsedBytes));
        Assert.Equal(current.SizeBytes, (await f.Db.Tenants.SingleAsync()).StorageUsedBytes);
        Assert.Equal(current.SizeBytes, (await f.Db.Departments.SingleAsync()).UsedBytes);
        Assert.Equal(current.SizeBytes, (await f.Db.StorageProviders.SingleAsync()).UsedCapacityBytes);
        if (shared) Assert.Equal(current.SizeBytes, (await f.Db.Departments.SingleAsync()).SharedUsedBytes);
        Assert.Equal(oldSize, (await f.Db.FileContentVersions.SingleAsync(v => v.DocumentVersion == 1)).RetainedStagingBytes);
        Assert.Single(await f.Db.DocumentOutboxMessages.ToArrayAsync()); Assert.Single(await f.Db.AuditLogs.ToArrayAsync());
        var job = await f.Db.ArchiveUpdateOperations.SingleAsync(); job.LeasedUntil = DateTimeOffset.UtcNow.AddSeconds(-1); await f.Db.SaveChangesAsync();
        await f.Service.CleanupAsync(job.Id, default); await f.Service.CleanupAsync(job.Id, default);
        Assert.Equal(oldSize, (await f.Db.StorageProviders.SingleAsync()).StagingUsedBytes);
        Assert.Contains(current.StorageKey, f.Bytes.Objects.Keys); Assert.Contains("old", f.Bytes.Objects.Keys);
    }

    [Fact]
    public async Task IdenticalKeyReplaysAndChangedPayloadConflictsWithoutDoubleReservations()
    {
        using var f = new Fixture(); await f.Initialize();
        var first = await f.Start(); var reserved = f.Provider.StagingUsedBytes;
        Assert.Equal(first.Id, (await f.Start()).Id); Assert.Equal(reserved, f.Provider.StagingUsedBytes);
        await Assert.ThrowsAsync<ArchiveUpdateConflictException>(() => f.Start(text: "changed"));
        Assert.Single(await f.Db.ArchiveUpdateOperations.ToArrayAsync());
    }

    [Fact]
    public async Task CompletedRequestReplaysWithoutPublishingAgain()
    {
        using var f = new Fixture(); await f.Initialize(); var first = await f.Start();
        await f.Service.ProcessAsync(first.Id, await f.Claim(first.Id), default);
        Assert.Equal("Completed", (await f.Start()).Status);
        Assert.Single(await f.Db.DocumentOutboxMessages.ToArrayAsync());
    }

    [Theory]
    [InlineData("viewer")]
    [InlineData("otherTenant")]
    [InlineData("legacyEditor")]
    [InlineData("uploadDenied")]
    public async Task UnauthorizedUpdatesNeverReadOrWriteStorage(string mode)
    {
        using var f = new Fixture(); await f.Initialize();
        if (mode == "viewer") f.Access.Setup(x => x.CheckAsync(f.Context, f.File.Id, PermissionNames.FileUpdate, It.IsAny<CancellationToken>())).ReturnsAsync((FileAccessGrant?)null);
        if (mode == "legacyEditor") { f.File.OwnerId = Guid.NewGuid(); f.File.DriveOwnerId = f.File.OwnerId; await f.Db.SaveChangesAsync(); }
        if (mode == "uploadDenied")
        {
            var input = await f.Snapshots.Object.ReadAsync(f.Context.Actor, new("tenant", f.Context.TenantId), default);
            f.Snapshots.Setup(x => x.ReadAsync(f.Context.Actor, It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(input with { User = input.User! with { Permissions = new HashSet<string>() } });
        }
        var context = mode == "otherTenant" ? f.Context with { TenantId = Guid.NewGuid() } : f.Context;
        await Assert.ThrowsAnyAsync<Exception>(() => f.Service.StartAsync(context, f.File.Id, 1, "Project", "keepBoth", "key",
            new[] { Source("new.txt", "new") }, Array.Empty<string>(), default));
        Assert.Empty(f.Bytes.Intents); Assert.Equal(0, f.Bytes.Reads); Assert.Empty(await f.Db.ArchiveUpdateOperations.ToArrayAsync());
    }

    [Theory]
    [InlineData("scan")]
    [InlineData("version")]
    [InlineData("location")]
    [InlineData("revoked")]
    [InlineData("cancelled")]
    public async Task FailedUpdateLeavesOriginalVisible(string reason)
    {
        using var f = new Fixture(); await f.Initialize(); var first = await f.Start(); var lease = await f.Claim(first.Id);
        if (reason == "scan") f.Scanner.Setup(x => x.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>())).ReturnsAsync(VirusScanResult.Failed("SCAN_UNAVAILABLE"));
        if (reason == "version") { f.File.DocumentVersion++; await f.Db.SaveChangesAsync(); }
        if (reason == "location") { f.File.FolderId = Guid.NewGuid(); await f.Db.SaveChangesAsync(); }
        if (reason == "revoked") f.Access.Reset();
        if (reason == "cancelled") await f.Service.CancelAsync(f.Context, first.Id, default);
        if (reason == "cancelled") await f.Service.ProcessAsync(first.Id, lease, default);
        else await Assert.ThrowsAnyAsync<Exception>(() => f.Service.ProcessAsync(first.Id, lease, default));
        Assert.Equal("old", (await f.Db.FileEntries.AsNoTracking().SingleAsync()).StorageKey);
        Assert.Empty(await f.Db.DocumentOutboxMessages.ToArrayAsync());
    }

    [Fact]
    public async Task QuotaHeadroomAndInvalidDestinationRejectBeforeDurableUpload()
    {
        using var f = new Fixture(); await f.Initialize();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Start("Project/missing"));
        f.Provider.TotalCapacityBytes = f.Provider.UsedCapacityBytes + 1; await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UploadQuotaExceededException>(() => f.Start());
        Assert.Empty(f.Bytes.Intents);
    }

    [Fact]
    public async Task LostStagingAcknowledgementIsRecoveredByIntentAndTerminalCleanupRefundsOnce()
    {
        using var f = new Fixture(); await f.Initialize(); var status = await f.Start();
        var job = await f.Db.ArchiveUpdateOperations.SingleAsync(); job.Status = "Preparing"; job.AdditionKey = null; await f.Db.SaveChangesAsync();
        await f.Service.RecoverPreparingAsync(job.Id, default); Assert.Equal("Queued", job.Status); Assert.NotNull(job.AdditionKey);
        await f.Service.CancelAsync(f.Context, job.Id, default); await f.Service.CleanupAsync(job.Id, default); await f.Service.CleanupAsync(job.Id, default);
        Assert.Equal(0, f.Provider.StagingUsedBytes); Assert.Single(f.Bytes.Objects); Assert.Contains("old", f.Bytes.Objects.Keys);
        Assert.Null(await f.Service.StatusAsync(f.Context with { Actor = new(Guid.NewGuid(), Guid.NewGuid()) }, status.Id, default));
    }

    [Theory]
    [InlineData("keepBoth", "same (1).txt", "new")]
    [InlineData("replace", "same.txt", "new")]
    [InlineData("skip", "same.txt", "old")]
    public async Task ConflictsResolveWithinTheFullRelativePath(string conflict, string expected, string text)
    {
        var builder = new ZipPackageBuilder(); var storage = new Storage();
        var original = await builder.BuildAsync(new[] { Source("Root/same.txt", "old"), Source("Root/Nested/same.txt", "nested") }, new[] { "Root/Empty" }, false, default);
        var additions = await builder.BuildAsync(new[] { Source("same.txt", "new") }, Array.Empty<string>(), false, default);
        await using var old = original.Content; await using var added = additions.Content;
        using var a = new MemoryStream(); using var b = new MemoryStream(); await old.CopyToAsync(a); await added.CopyToAsync(b);
        storage.Objects["old"] = a.ToArray(); storage.Objects["added"] = b.ToArray();
        var merged = await new ZipPackageUpdater(new ZipRangeExtractor()).MergeAsync(storage, "old", a.Length, original.Members,
            "added", b.Length, additions.Members, "Root", conflict, 100_000, default);
        await using var output = merged.Content; using var zip = new ZipArchive(output, ZipArchiveMode.Read, true);
        using var reader = new StreamReader(zip.GetEntry("Root/" + expected)!.Open()); Assert.Equal(text, await reader.ReadToEndAsync());
        Assert.NotNull(zip.GetEntry("Root/Nested/same.txt")); Assert.NotNull(zip.GetEntry("Root/Empty/"));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/root.txt")]
    [InlineData("bad\\file.txt")]
    [InlineData("evil.exe")]
    public async Task AdditionsRejectUnsafePathsAndTypes(string path)
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => new ZipPackageUpdater(new ZipRangeExtractor())
            .BuildAdditionsAsync(new[] { Source(path, "x") }, Array.Empty<string>(), 1_000_000, default));
    }

    [Fact]
    public async Task LargeAdditionsUseConfiguredLimitInsteadOfSmallPackageLimit()
    {
        const long length = 100L * 1024 * 1024 + 1;
        var updater = new ZipPackageUpdater(new ZipRangeExtractor());
        var addition = await updater.BuildAdditionsAsync(new[] { new ArchiveSource("large.bin", () => new ZeroStream(length), length) },
            Array.Empty<string>(), length + 10_000, default);
        await using var content = addition.Content;
        Assert.Equal(length, Assert.Single(addition.Members).SizeBytes);
        Assert.True(content.Length < length);
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, true);
        Assert.Equal(length, zip.GetEntry("large.bin")!.Length);
    }

    private sealed class ZeroStream(long length) : Stream
    {
        private long position;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => length; public override long Position { get => position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        { var size = (int)Math.Min(count, length - position); Array.Clear(buffer, offset, size); position += size; return size; }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task RebuildRejectsDirectoryFileCollisionsAndCancelledWork()
    {
        var builder = new ZipPackageBuilder(); var storage = new Storage();
        var original = await builder.BuildAsync(new[] { Source("Root/Conflict", "old") }, Array.Empty<string>(), false, default);
        var additions = await builder.BuildAsync(new[] { Source("Conflict/new.txt", "new") }, Array.Empty<string>(), false, default);
        await using var old = original.Content; await using var added = additions.Content;
        using var a = new MemoryStream(); using var b = new MemoryStream(); await old.CopyToAsync(a); await added.CopyToAsync(b);
        storage.Objects["old"] = a.ToArray(); storage.Objects["added"] = b.ToArray();
        var updater = new ZipPackageUpdater(new ZipRangeExtractor());
        await Assert.ThrowsAsync<ArgumentException>(() => updater.MergeAsync(storage, "old", a.Length, original.Members,
            "added", b.Length, additions.Members, "Root", "replace", 100_000, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.MergeAsync(storage, "old", a.Length, original.Members,
            "added", b.Length, additions.Members, "", "keepBoth", 100_000, new CancellationToken(true)));
    }

    [Fact]
    public async Task ExistingSharesSeeNewManifestAndCanDownloadTheAddedMember()
    {
        using var f = new Fixture(); await f.Initialize();
        var receiver = Guid.NewGuid();
        f.Db.FileShares.Add(new CleanArchCqrs.Domain.Entities.FileShare { FileEntryId = f.File.Id, SharedWithUserId = receiver, CanRead = true }); await f.Db.SaveChangesAsync();
        var started = await f.Start(); await f.Service.ProcessAsync(started.Id, await f.Claim(started.Id), default);
        var shared = await f.Db.FileShares.SingleAsync(); Assert.True(shared.CanRead); Assert.False(shared.CanWrite);
        Assert.Equal(f.File.Id, shared.FileEntryId); Assert.Equal(receiver, shared.SharedWithUserId);
        var context = f.Context with { Actor = new(receiver, Guid.NewGuid()) };
        var resolver = new Mock<IFileAccessContextResolver>(); resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(context);
        var tree = await new GetArchiveTreeQueryHandler(f.Db, resolver.Object, f.Access.Object).Handle(new(f.File.Id), default);
        var member = Assert.Single(tree.Value!.Where(m => m.Path == "Project/added.txt"));
        Assert.Equal(2, member.DocumentVersion);
        var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(f.Storage.Object);
        var result = await new DownloadArchiveMemberQueryHandler(f.Db, resolver.Object, f.Access.Object, factory.Object, new ZipRangeExtractor())
            .Handle(new(f.File.Id, member.Id), default);
        Assert.True(result.IsSuccess); await using var stream = result.Value!.Stream; using var reader = new StreamReader(stream);
        Assert.Equal("new", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task CompositeAllocationPackagesFailClosedInsteadOfMisaccountingPrimaryQuota()
    {
        using var f = new Fixture(); await f.Initialize();
        var version = await f.Db.FileContentVersions.SingleAsync();
        f.Db.FileChunks.AddRange(new FileChunk { FileContentVersionId = version.Id, SequenceNumber = 0, SizeBytes = 10,
                StorageProviderId = f.Provider.Id, AllocationId = f.Allocation.Id, ObjectKey = "part-0", Status = ChunkStatus.OnDrive },
            new FileChunk { FileContentVersionId = version.Id, SequenceNumber = 1, Offset = 10, SizeBytes = f.File.SizeBytes - 10,
                StorageProviderId = f.Provider.Id, AllocationId = f.Allocation.Id, ObjectKey = "part-1", Status = ChunkStatus.OnDrive });
        await f.Db.SaveChangesAsync();
        Assert.False((await f.Service.ContextAsync(f.Context, f.File.Id, default)).CanUpload);
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => f.Start()); Assert.Empty(f.Bytes.Intents);
    }

    [Fact]
    public async Task ExpiredWorkerCannotOverwriteSuccessorReceiptOrDeleteItsPublishedZip()
    {
        using var f = new Fixture(); await f.Initialize(); var status = await f.Start(); var lease = await f.Claim(status.Id);
        var job = await f.Db.ArchiveUpdateOperations.SingleAsync();
        f.Storage.As<IIntentObjectStorage>().Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), job.OutputIntentId,
            It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Stream stream, Guid intentId, string type, string? parent, CancellationToken ct) =>
            {
                var late = await f.Bytes.UploadForIntentAsync(stream, intentId, type, parent, ct);
                f.Bytes.Objects["winner"] = f.Bytes.Objects["old"]; f.Bytes.Intents[intentId].Add("winner");
                job.LeaseId = Guid.NewGuid(); job.Status = "Completed"; job.OutputKey = "winner";
                job.LeasedUntil = DateTimeOffset.UtcNow.AddSeconds(-1); job.PublishedVersion = 2;
                f.File.DocumentVersion = 2; f.File.StorageKey = "winner"; await f.Db.SaveChangesAsync(ct);
                return late;
            });
        await Assert.ThrowsAsync<ArchiveUpdateConflictException>(() => f.Service.ProcessAsync(job.Id, lease, default));
        Assert.Equal("winner", (await f.Db.ArchiveUpdateOperations.AsNoTracking().SingleAsync()).OutputKey);
        await f.Service.CleanupAsync(job.Id, default);
        Assert.Contains("winner", f.Bytes.Objects.Keys); Assert.Equal("winner", (await f.Db.FileEntries.AsNoTracking().SingleAsync()).StorageKey);
    }
}
