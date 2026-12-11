using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services.Storage;
using CleanArchCqrs.Infrastructure.StorageMoves;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CleanArchCqrs.Tests.Drive;

public class PhysicalFirstMoveTests
{
    private sealed class Rig : IDisposable
    {
        public readonly ServiceProvider Services;
        public readonly IServiceScope Scope;
        public AppDbContext Db => Scope.ServiceProvider.GetRequiredService<AppDbContext>();
        public PhysicalFirstMoveService Moves => Scope.ServiceProvider.GetRequiredService<PhysicalFirstMoveService>();
        public readonly Tree Storage = new();
        public readonly FailCommitInterceptor Commit = new();
        public readonly Guid Tenant = Guid.NewGuid(), Actor = Guid.NewGuid(), Provider = Guid.NewGuid();
        public readonly Folder Source = new() { Name = "Source" }, Target = new() { Name = "Target" };
        public readonly FileEntry File = new() { Name = "Document.zip", StorageKey = "zip", ArchiveKind = "folder" };
        public DriveRef Drive => new(DriveKind.Personal, Actor, Tenant, null);
        public Rig()
        {
            var name = Guid.NewGuid().ToString();
            var current = new Mock<ICurrentUserService>(); current.SetupGet(u => u.UserId).Returns(Actor);
            var factory = new Mock<IStorageServiceFactory>(); factory.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(Storage);
            var services = new ServiceCollection();
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name).AddInterceptors(Commit)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
            services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
            var resolver = new Mock<IFileAccessContextResolver>();
            var sessionId = Guid.NewGuid();
            resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
                new CleanArchCqrs.Application.Common.Models.Files.FileAccessContext(new(Actor, sessionId), Tenant));
            services.AddSingleton(resolver.Object);
            var snapshots = new Mock<IAccessSnapshotStore>();
            snapshots.Setup(s => s.ReadAsync(It.IsAny<CleanArchCqrs.Application.Common.Authorization.ActorIdentity>(),
                It.IsAny<CleanArchCqrs.Application.Common.Authorization.AuthorizationTarget>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CleanArchCqrs.Application.Common.Authorization.AccessEvaluationInput(
                    new(Actor, Tenant, null, true, 1, new HashSet<string>(), new HashSet<string>()),
                    new(sessionId, Actor, true, DateTimeOffset.UtcNow.AddHours(1), 1, true), null, [],
                    [new("global", 1, false, true)], true, DateTimeOffset.UtcNow, "test", new("none", null))
                    { Identity = new(true, true, 1) });
            services.AddSingleton(snapshots.Object);
            var clock = new Mock<IDateTimeProvider>(); clock.SetupGet(c => c.UtcNow).Returns(() => DateTime.UtcNow);
            services.AddSingleton(clock.Object); services.AddSingleton(current.Object); services.AddSingleton(factory.Object);
            services.AddScoped<IExternalFolderService, ExternalFolderService>();
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<PhysicalFirstMoveService>>(NullLogger<PhysicalFirstMoveService>.Instance);
            services.AddScoped<PhysicalFirstMoveService>();
            services.AddScoped<FolderStorageLifecycle>();
            services.AddScoped<FileStorageRelocation>();
            services.AddScoped<StoragePlacementRecovery>();
            Services = services.BuildServiceProvider(); Scope = Services.CreateScope();
            Db.Database.EnsureCreated();
            var tenantRow = new Tenant { Id = Tenant, Code = "TEN", Name = "Tenant" };
            var departmentRow = new Department { TenantId = Tenant, Tenant = tenantRow, Name = "Dept", Code = "DEPT" };
            Db.Tenants.Add(tenantRow); Db.Departments.Add(departmentRow);
            Db.Users.Add(new User(Tenant, departmentRow.Id, "owner@example.test", "Owner", "", null) { Id = Actor });
            Map(new(ExternalFolderNodeKind.Tenant, Tenant), "tenant");
            Map(new(ExternalFolderNodeKind.Department, departmentRow.Id), "department");
            Storage.Items["tenant"] = new("tenant", "cloud", "TEN", true);
            Storage.Items["department"] = new("department", "tenant", "TEN-DEPT", true);
            foreach (var folder in new[] { Source, Target })
            { folder.TenantId = Tenant; folder.OwnerId = Actor; folder.DriveOwnerId = Actor; }
            File.TenantId = Tenant; File.OwnerId = Actor; File.DriveOwnerId = Actor;
            File.StorageProviderId = Provider; File.FolderId = Source.Id;
            Db.Folders.AddRange(Source, Target); Db.FileEntries.Add(File);
            Db.StorageProviders.Add(new StorageProvider { Id = Provider, Type = StorageProviderType.GoogleDrive, Name = "Test", ConfigEncrypted = "{}", RootFolderId = "cloud" });
            Db.QuotaAllocations.Add(new QuotaAllocation { TenantId = Tenant, OwnerKind = QuotaOwnerKind.User,
                OwnerId = Actor, StorageProviderId = Provider, GrantedBytes = 100000 });
            Map(StorageNode.DriveRoot(DriveKind.Personal, Actor), "personal");
            Map(StorageNode.ForFolder(Source.Id), "source"); Map(StorageNode.ForFolder(Target.Id), "target");
            Storage.Items["personal"] = new("personal", "department", "Personal", true);
            Storage.Items["source"] = new("source", "personal", "Source", true);
            Storage.Items["target"] = new("target", "personal", "Target", true);
            Storage.Items["zip"] = new("zip", "source", "Document.zip", false);
            Db.SaveChanges();
        }
        public void Map(StorageNode node, string id) => Db.ExternalFolders.Add(new ExternalFolder {
            TenantId = Tenant, StorageProviderId = Provider, NodeId = node.Id, NodeKind = node.Kind, ExternalFolderId = id });
        public PhysicalMoveIntent Intent(bool folder = false, string? key = null) =>
            new(folder, folder ? Source.Id : File.Id, Target.Id, Drive, 1, folder ? "Source" : "Document.zip", key);
        public void Dispose() { Scope.Dispose(); Services.Dispose(); }
    }

    private sealed class FailCommitInterceptor : SaveChangesInterceptor
    {
        public bool Fail { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && eventData.Context!.ChangeTracker.Entries<StorageMoveOperation>()
                .Any(e => e.Entity.State == "Completed" && e.State == EntityState.Modified))
            { Fail = false; throw new DbUpdateException("Simulated commit failure"); }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Tree : IStorageService, IStorageTreeOperations
    {
        public Dictionary<string, StorageTreeItem> Items { get; } = new();
        public List<string> Calls { get; } = new();
        public Func<string, string, bool>? Fail { get; set; }
        public bool FailNextCreate { get; set; }
        public readonly List<string> Inspected = [];
        public Task<StorageTreeItem> InspectTreeItemAsync(string id, CancellationToken ct) { Inspected.Add(id); return Task.FromResult(Items[id]); }
        public Task<IReadOnlyList<StorageTreeItem>> ListTreeChildrenAsync(string id, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StorageTreeItem>>(Items.Values.Where(i => i.ParentId == id).ToArray());
        public Task RelocateTreeItemAsync(string id, string parent, string name, CancellationToken ct)
        {
            Calls.Add(id + ":" + parent);
            // Simulate a remote success followed by a lost acknowledgement.
            Items[id] = Items[id] with { ParentId = parent, Name = name };
            if (Fail?.Invoke(id, parent) == true) throw new IOException("Simulated provider response loss");
            return Task.CompletedTask;
        }
        public Task<string> CreateFolderAsync(string name, string? parent = null, CancellationToken cancellationToken = default)
        {
            var existing = Items.Values.FirstOrDefault(i => i.Name == name && i.ParentId == parent && i.IsFolder);
            if (existing is not null) return Task.FromResult(existing.Id);
            var id = Guid.NewGuid().ToString("N"); Items[id] = new(id, parent, name, true);
            if (FailNextCreate) { FailNextCreate = false; throw new IOException("Lost creation response"); }
            return Task.FromResult(id);
        }
        public Task<string?> FindFolderIdByNameAsync(string name, string? parent = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.Values.FirstOrDefault(i => i.Name == name && i.ParentId == parent && i.IsFolder)?.Id);
        public Task MoveItemAsync(string id, string parent, CancellationToken cancellationToken = default) => RelocateTreeItemAsync(id, parent, Items[id].Name, cancellationToken);
        public Task<string> UploadFileAsync(Stream stream, string fileName, string contentType, string? parentFolderId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Stream> DownloadFileAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteFileAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StorageQuotaDto> GetProviderQuotaAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteFolderAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task HandoverProvisioningIsStagedWithCallerCommitAndRecoveredWithoutScanning()
    {
        using var r = new Rig();
        var folder = new Folder { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor, Name = "Handover" };
        await r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().StageAsync(folder, r.Drive, default);
        using (var before = r.Services.CreateScope())
            Assert.Empty(before.ServiceProvider.GetRequiredService<AppDbContext>().StorageMoveOperations);
        Assert.Empty(r.Storage.Calls);
        await r.Db.SaveChangesAsync();
        Assert.DoesNotContain(r.Db.Folders.AsNoTracking(), f => f.Id == folder.Id);
        var op = r.Db.StorageMoveOperations.Single();
        using var restart = r.Services.CreateScope();
        await restart.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().RecoverAsync(op.Id, default);
        Assert.Contains(r.Db.Folders.AsNoTracking(), f => f.Id == folder.Id);
        var map = r.Db.ExternalFolders.Single(m => m.NodeId == folder.Id);
        Assert.Equal("personal", r.Storage.Items[map.ExternalFolderId].ParentId);
        Assert.DoesNotContain(map.ExternalFolderId, r.Storage.Inspected);
    }

    [Fact]
    public async Task FailedHandoverIsHiddenAndTargetedRecoveryAlignsOnlyRecordedResource()
    {
        using var r = new Rig();
        r.File.FolderId = r.Target.Id; await r.Db.SaveChangesAsync();
        var service = r.Scope.ServiceProvider.GetRequiredService<StoragePlacementRecovery>();
        await service.RecordAsync(r.File.Id, false, default);
        Assert.Empty(r.Db.FileEntries.AsNoTracking());
        await service.RecoverAsync(r.Db.StorageMoveOperations.Single().Id, default);
        Assert.Equal("target", r.Storage.Items["zip"].ParentId);
        Assert.Single(r.Db.FileEntries.AsNoTracking());
        Assert.DoesNotContain(r.Storage.Calls, c => c.StartsWith("source:"));
    }

    [Fact]
    public async Task RootFileRestoreRecordsRecoveryBeforeChangingLogicalMapping()
    {
        using var r = new Rig();
        r.File.IsDeleted = true; r.File.Lifecycle = FileLifecycle.Binned;
        await r.Db.SaveChangesAsync();
        var journal = await r.Scope.ServiceProvider.GetRequiredService<FileStorageRelocation>()
            .PrepareRootRestoreAsync(r.File, r.Actor, default);
        Assert.Equal("personal", r.Storage.Items["zip"].ParentId);
        Assert.Equal(r.Source.Id, r.Db.FileEntries.IgnoreQueryFilters().AsNoTracking().Single().FolderId);
        Assert.Equal("Moving", journal.State);
        // Simulate outer lifecycle transaction aborting before it can commit Completed.
        using var recovery = r.Services.CreateScope();
        await recovery.ServiceProvider.GetRequiredService<PhysicalFirstMoveService>().RecoverAsync(journal.Id, default);
        Assert.Equal("source", r.Storage.Items["zip"].ParentId);
    }

    [Fact]
    public async Task FolderMovePreservesPartialBranchesAcrossProviders()
    {
        using var r = new Rig();
        var second = new StorageProvider { Type = StorageProviderType.GoogleDrive, Name = "Second", ConfigEncrypted = "{}", RootFolderId = "cloud2" };
        r.Db.StorageProviders.Add(second);
        var leaf = new Folder { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor, ParentFolderId = r.Source.Id, Name = "Leaf" };
        r.Db.Folders.Add(leaf); r.Map(StorageNode.ForFolder(leaf.Id), "leaf");
        r.Storage.Items["leaf"] = new("leaf", "source", "Leaf", true);
        void Map2(StorageNode node, string id, string parent)
        {
            r.Db.ExternalFolders.Add(new ExternalFolder { TenantId = r.Tenant, StorageProviderId = second.Id,
                NodeKind = node.Kind, NodeId = node.Id, ExternalFolderId = id });
            r.Storage.Items[id] = new(id, parent, id, true);
        }
        Map2(new(ExternalFolderNodeKind.Tenant, r.Tenant), "tenant2", "cloud2");
        Map2(new(ExternalFolderNodeKind.Department, r.Db.Departments.Single().Id), "department2", "tenant2");
        Map2(StorageNode.DriveRoot(DriveKind.Personal, r.Actor), "personal2", "department2");
        Map2(StorageNode.ForFolder(r.Source.Id), "source2", "personal2");
        await r.Db.SaveChangesAsync();
        await r.Moves.ExecuteAsync(r.Intent(true), _ => { r.Source.ParentFolderId = r.Target.Id; return Task.CompletedTask; }, default);
        Assert.DoesNotContain(r.Db.ExternalFolders, m => m.NodeId == leaf.Id && m.StorageProviderId == second.Id);
        Assert.Equal("source", r.Storage.Items["leaf"].ParentId);
        Assert.Equal(r.Db.ExternalFolders.Single(m => m.NodeId == r.Target.Id && m.StorageProviderId == second.Id).ExternalFolderId,
            r.Storage.Items["source2"].ParentId);
    }

    [Fact]
    public async Task NewFolderPrefersExistingParentProviderRatherThanMirroringAllEligibleDrives()
    {
        using var r = new Rig();
        var second = new StorageProvider { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Type = StorageProviderType.GoogleDrive, Name = "Second", ConfigEncrypted = "{}" };
        r.Db.StorageProviders.Add(second);
        r.Db.QuotaAllocations.Add(new QuotaAllocation { TenantId = r.Tenant, OwnerKind = QuotaOwnerKind.User,
            OwnerId = r.Actor, StorageProviderId = second.Id, GrantedBytes = 100000 });
        await r.Db.SaveChangesAsync();
        var folder = new Folder { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor,
            ParentFolderId = r.Source.Id, Name = "One home" };
        await r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().CreateAsync(folder, r.Drive, default);
        var home = Assert.Single(r.Db.ExternalFolders.Where(m => m.NodeId == folder.Id));
        Assert.Equal(r.Provider, home.StorageProviderId);
    }

    [Fact]
    public async Task NewEmptyFolderHasOnePhysicalHomeAndNoAfterCreateInspection()
    {
        using var r = new Rig();
        var folder = new Folder { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor,
            ParentFolderId = r.Source.Id, Name = "Empty" };
        await r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().CreateAsync(folder, r.Drive, default);
        var mapping = Assert.Single(r.Db.ExternalFolders.Where(m => m.NodeId == folder.Id));
        Assert.Equal(r.Provider, mapping.StorageProviderId);
        Assert.Equal("source", r.Storage.Items[mapping.ExternalFolderId].ParentId);
        Assert.DoesNotContain(mapping.ExternalFolderId, r.Storage.Inspected);
        Assert.False(folder.IsStoragePending);
        Assert.Equal("Completed", r.Db.StorageMoveOperations.Single().State);
    }

    [Fact]
    public async Task LostCreateResponseStaysPendingAndTargetedRecoveryReusesSameFolder()
    {
        using var r = new Rig();
        r.Storage.FailNextCreate = true;
        var folder = new Folder { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor,
            ParentFolderId = r.Source.Id, Name = "Pending" };
        var service = r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>();
        await Assert.ThrowsAsync<StorageMoveException>(() => service.CreateAsync(folder, r.Drive, default));
        Assert.False(await r.Db.Folders.AnyAsync(f => f.Id == folder.Id));
        Assert.True((await r.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == folder.Id)).IsStoragePending);
        var count = r.Storage.Items.Count;
        var op = await r.Db.StorageMoveOperations.IgnoreQueryFilters().SingleAsync();
        using var fresh = r.Services.CreateScope();
        await fresh.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().RecoverAsync(op.Id, default);
        Assert.Equal(count, r.Storage.Items.Count);
        Assert.True(await r.Db.Folders.AsNoTracking().AnyAsync(f => f.Id == folder.Id));
    }

    [Fact]
    public async Task CachedFolderPathIsCheckedBeforeUseAndMisplacementDoesNotCreateReplacement()
    {
        using var r = new Rig();
        r.Storage.Items["source"] = r.Storage.Items["source"] with { ParentId = "target" };
        var count = r.Storage.Items.Count;
        await Assert.ThrowsAsync<BusinessRuleException>(() => r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>()
            .EnsureAsync(r.Source.Id, default));
        Assert.Equal(count, r.Storage.Items.Count); Assert.Empty(r.Storage.Calls);
    }

    [Fact]
    public async Task FileMovesBeforeLogicalPlacementAndKeepsObjectIdAndZipIdentity()
    {
        using var r = new Rig();
        var report = await r.Moves.ReportAsync(r.Intent(), default);
        Assert.True(report.CanMove, report.IssueCode);
        await r.Moves.ExecuteAsync(r.Intent(key: "retry-key"), _ => {
            Assert.Equal("target", r.Storage.Items["zip"].ParentId);
            Assert.Equal(r.Source.Id, r.Db.FileEntries.AsNoTracking().Single().FolderId);
            r.File.FolderId = r.Target.Id; return Task.CompletedTask;
        }, default);
        Assert.Equal(r.Target.Id, (await r.Db.FileEntries.AsNoTracking().SingleAsync()).FolderId);
        Assert.Equal("zip", r.File.StorageKey); Assert.Equal("folder", r.File.ArchiveKind);
        Assert.Equal("Completed", (await r.Db.StorageMoveOperations.SingleAsync()).State);
        await r.Moves.ExecuteAsync(r.Intent(key: "retry-key"), _ => throw new Exception("Must not repeat"), default);
        Assert.Single(r.Storage.Calls);
        // An old key cannot claim the old result after a later move supersedes it.
        r.File.FolderId = r.Source.Id;
        r.Storage.Items["zip"] = r.Storage.Items["zip"] with { ParentId = "source" };
        await r.Db.SaveChangesAsync();
        var superseded = await Assert.ThrowsAsync<BusinessRuleException>(() => r.Moves.ExecuteAsync(
            r.Intent(key: "retry-key"), _ => throw new Exception("Must not run"), default));
        Assert.Equal("MOVE_RESULT_SUPERSEDED", superseded.Message);
    }

    [Fact]
    public async Task FolderMoveAlignsOldMetadataOnlyFilesBeforeMovingContainer()
    {
        using var r = new Rig();
        r.Storage.Items["zip"] = r.Storage.Items["zip"] with { ParentId = "personal" };
        await r.Moves.ExecuteAsync(r.Intent(true), _ => {
            Assert.Equal("source", r.Storage.Items["zip"].ParentId);
            Assert.Equal("target", r.Storage.Items["source"].ParentId);
            r.Source.ParentFolderId = r.Target.Id; return Task.CompletedTask;
        }, default);
        Assert.Equal(new[] { "zip:source", "source:target" }, r.Storage.Calls);
    }

    [Fact]
    public async Task UnknownPhysicalChildBlocksMoveAndReadOnlyReportDoesNotProvisionOrRelocate()
    {
        using var r = new Rig();
        r.Storage.Items["untracked"] = new("untracked", "source", "Other", false);
        var count = r.Storage.Items.Count;
        var report = await r.Moves.ReportAsync(r.Intent(true), default);
        Assert.False(report.CanMove); Assert.Equal("STORAGE_TREE_DRIFT_UNEXPECTED_CHILD", report.IssueCode);
        Assert.Equal(count, r.Storage.Items.Count); Assert.Empty(r.Storage.Calls);
        await Assert.ThrowsAsync<StorageMoveException>(() => r.Moves.ExecuteAsync(r.Intent(true), _ => throw new Exception(), default));
        Assert.Equal("personal", r.Storage.Items["source"].ParentId);
        Assert.Equal("RolledBack", (await r.Db.StorageMoveOperations.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task LostProviderAcknowledgementAndLogicalFailureRestoreActualOldParent()
    {
        using var r = new Rig();
        r.Storage.Items["zip"] = r.Storage.Items["zip"] with { ParentId = "personal" };
        r.Storage.Fail = (_, parent) => parent == "target";
        await Assert.ThrowsAsync<StorageMoveException>(() => r.Moves.ExecuteAsync(r.Intent(), _ => throw new Exception(), default));
        Assert.Equal("personal", r.Storage.Items["zip"].ParentId);
        Assert.Equal(r.Source.Id, r.Db.FileEntries.AsNoTracking().Single().FolderId);
        Assert.Equal("RolledBack", r.Db.StorageMoveOperations.AsNoTracking().Single().State);
    }

    [Fact]
    public async Task LogicalFailureRollsBackAllPlannedStepsWithoutSavingMapping()
    {
        using var r = new Rig();
        await Assert.ThrowsAsync<StorageMoveException>(() => r.Moves.ExecuteAsync(r.Intent(true), _ => {
            r.Source.ParentFolderId = r.Target.Id;
            r.Commit.Fail = true;
            return Task.CompletedTask;
        }, default));
        Assert.Equal("personal", r.Storage.Items["source"].ParentId);
        Assert.Null(r.Db.Folders.AsNoTracking().Single(f => f.Id == r.Source.Id).ParentFolderId);
    }

    [Fact]
    public async Task FailureOnSecondProviderRestoresBothProvidersAndAllVersions()
    {
        using var r = new Rig();
        var second = new StorageProvider { Type = StorageProviderType.GoogleDrive, Name = "Second", ConfigEncrypted = "{}", RootFolderId = "cloud2" };
        r.Db.StorageProviders.Add(second);
        r.Db.ExternalFolders.AddRange(
            new ExternalFolder { TenantId = r.Tenant, StorageProviderId = second.Id, NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = r.Actor, ExternalFolderId = "personal2" },
            new ExternalFolder { TenantId = r.Tenant, StorageProviderId = second.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = r.Target.Id, ExternalFolderId = "target2" });
        r.Db.FileContentVersions.Add(new FileContentVersion { TenantId = r.Tenant, FileId = r.File.Id,
            ProviderId = second.Id, ObjectKey = "zip2", DocumentVersion = 2 });
        r.Db.ExternalFolders.AddRange(
            new ExternalFolder { TenantId = r.Tenant, StorageProviderId = second.Id, NodeKind = ExternalFolderNodeKind.Tenant, NodeId = r.Tenant, ExternalFolderId = "tenant2" },
            new ExternalFolder { TenantId = r.Tenant, StorageProviderId = second.Id, NodeKind = ExternalFolderNodeKind.Department, NodeId = r.Db.Departments.Single().Id, ExternalFolderId = "department2" });
        r.Storage.Items["tenant2"] = new("tenant2", "cloud2", "Tenant", true);
        r.Storage.Items["department2"] = new("department2", "tenant2", "Dept", true);
        r.Storage.Items["personal2"] = new("personal2", "department2", "Personal", true);
        r.Storage.Items["target2"] = new("target2", "personal2", "Target", true);
        r.Storage.Items["zip2"] = new("zip2", "personal2", "Version.zip", false);
        await r.Db.SaveChangesAsync();
        r.Storage.Fail = (id, parent) => id == "zip2" && parent == "target2";
        await Assert.ThrowsAsync<StorageMoveException>(() => r.Moves.ExecuteAsync(r.Intent(), _ => Task.CompletedTask, default));
        Assert.Equal("source", r.Storage.Items["zip"].ParentId);
        Assert.Equal("personal2", r.Storage.Items["zip2"].ParentId);
        Assert.Equal(r.Source.Id, r.Db.FileEntries.AsNoTracking().Single().FolderId);
    }

    [Fact]
    public async Task EmptyFolderIsProvisionedBeforeMovingAndActiveUploadsBlockMoves()
    {
        using var r = new Rig();
        var empty = new Folder { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor, Name = "Empty" };
        r.Db.Folders.Add(empty); await r.Db.SaveChangesAsync();
        await r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().EnsureAsync(empty.Id, default);
        await r.Moves.ExecuteAsync(new(true, empty.Id, r.Target.Id, r.Drive, 1, "Empty"), _ => {
            empty.ParentFolderId = r.Target.Id; return Task.CompletedTask;
        }, default);
        Assert.NotEmpty(r.Storage.Calls);
        r.Db.FileUploadSessions.Add(new FileUploadSession { TenantId = r.Tenant, FileId = r.File.Id, Status = FileUploadStatus.Pending });
        await r.Db.SaveChangesAsync();
        var report = await r.Moves.ReportAsync(r.Intent(), default);
        Assert.Equal("MOVE_ACTIVE_UPLOADS_MUST_DRAIN", report.IssueCode);
    }

    [Fact]
    public async Task DuplicateObjectReferencesInsideSameSubtreeAreNotSilentlyMovedToOneParent()
    {
        using var r = new Rig();
        r.Db.FileEntries.Add(new FileEntry { TenantId = r.Tenant, OwnerId = r.Actor, DriveOwnerId = r.Actor,
            FolderId = r.Source.Id, StorageProviderId = r.Provider, StorageKey = "zip", Name = "Alias.zip" });
        await r.Db.SaveChangesAsync();
        var report = await r.Moves.ReportAsync(r.Intent(true), default);
        Assert.False(report.CanMove); Assert.Equal("STORAGE_OBJECT_SHARED_MAPPING", report.IssueCode);
        Assert.Empty(r.Storage.Calls);
    }

    [Fact]
    public async Task RootMoveResolvesPersonalContainerAndNeverMovesToDepartmentOrTenant()
    {
        using var r = new Rig();
        await r.Moves.ExecuteAsync(r.Intent() with { DestinationId = null }, _ => {
            Assert.Equal("personal", r.Storage.Items["zip"].ParentId);
            r.File.FolderId = null; return Task.CompletedTask;
        }, default);
        Assert.Null(r.Db.FileEntries.AsNoTracking().Single().FolderId);
    }

    [Fact]
    public async Task FailedRollbackRetainsFenceAndRecoveryCanBeRetriedAfterRestart()
    {
        using var r = new Rig();
        // A response is lost in both directions; rollback cannot be verified until next attempt.
        r.Storage.Fail = (_, _) => true;
        var error = await Assert.ThrowsAsync<StorageMoveException>(() => r.Moves.ExecuteAsync(r.Intent(), _ => Task.CompletedTask, default));
        Assert.True(error.RecoveryRequired);
        var op = await r.Db.StorageMoveOperations.AsNoTracking().SingleAsync();
        Assert.Equal("RecoveryRequired", op.State);
        r.Storage.Fail = null;
        using var scope = r.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PhysicalFirstMoveService>().RecoverAsync(op.Id, default);
        Assert.Equal("source", r.Storage.Items["zip"].ParentId);
        Assert.Equal("RolledBack", r.Db.StorageMoveOperations.AsNoTracking().Single().State);
    }

    [Fact]
    public async Task RecoveryUsesWriteAheadJournalEvenWithoutPerStepAcknowledgements()
    {
        using var r = new Rig();
        var op = new StorageMoveOperation { TenantId = r.Tenant, ActorId = r.Actor,
            ResourceId = r.File.Id, RequestKey = "crash", State = "Moving",
            StepsJson = JsonSerializer.Serialize(new[] { new StorageMoveStep(r.Provider, "zip", "source", "target", "Document.zip", "Document.zip") }) };
        r.Db.StorageMoveOperations.Add(op); await r.Db.SaveChangesAsync();
        r.Storage.Items["zip"] = r.Storage.Items["zip"] with { ParentId = "target" };
        await r.Moves.RecoverAsync(op.Id, default);
        Assert.Equal("source", r.Storage.Items["zip"].ParentId);
        Assert.Equal("RolledBack", op.State);
    }

    [Fact]
    public async Task RetainedVersionsMoveWithFileAndProvisioningCannotSavePendingPlacement()
    {
        using var r = new Rig();
        r.Db.FileContentVersions.Add(new FileContentVersion { TenantId = r.Tenant, FileId = r.File.Id,
            ProviderId = r.Provider, ObjectKey = "old-version", DocumentVersion = 1 });
        r.Storage.Items["old-version"] = new("old-version", "source", "old.zip", false);
        var mapping = await r.Db.ExternalFolders.SingleAsync(m => m.NodeId == r.Target.Id);
        r.Db.ExternalFolders.Remove(mapping); await r.Db.SaveChangesAsync();
        await r.Moves.ExecuteAsync(r.Intent(), _ => {
            Assert.Equal(r.Source.Id, r.Db.FileEntries.AsNoTracking().Single().FolderId);
            r.File.FolderId = r.Target.Id; return Task.CompletedTask;
        }, default);
        var target = await r.Db.ExternalFolders.AsNoTracking().SingleAsync(m => m.NodeId == r.Target.Id);
        Assert.Equal(target.ExternalFolderId, r.Storage.Items["zip"].ParentId);
        Assert.Equal(target.ExternalFolderId, r.Storage.Items["old-version"].ParentId);
    }

    [Theory]
    [InlineData(StorageProviderType.OneDrive)]
    [InlineData(StorageProviderType.S3)]
    public async Task FolderCreateAndMoveWorkForOneDriveAndS3(StorageProviderType providerType)
    {
        using var r = new Rig();
        var provider = await r.Db.StorageProviders.SingleAsync(p => p.Id == r.Provider);
        provider.Type = providerType;
        await r.Db.SaveChangesAsync();

        var created = new Folder
        {
            TenantId = r.Tenant,
            OwnerId = r.Actor,
            DriveOwnerId = r.Actor,
            ParentFolderId = r.Source.Id,
            Name = $"Folder-{providerType}"
        };
        await r.Scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().CreateAsync(created, r.Drive, default);

        var mapping = Assert.Single(r.Db.ExternalFolders.Where(m => m.NodeId == created.Id));
        Assert.Equal(r.Provider, mapping.StorageProviderId);
        Assert.False(created.IsStoragePending);

        if (providerType == StorageProviderType.S3)
        {
            // S3 uses virtual prefix paths (no IStorageTreeOperations); simulate an S3 service without IStorageTreeOperations.
            var s3Only = new S3StorageService("""{"endpoint":"https://s3.ap-southeast-1.amazonaws.com/","bucket":"b","region":"ap-southeast-1","accessKey":"a","secretKey":"s","capacityBytes":1000000}""");
            var s3Factory = new Mock<IStorageServiceFactory>();
            s3Factory.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(s3Only);
            var s3Current = new Mock<ICurrentUserService>();
            s3Current.SetupGet(u => u.UserId).Returns(r.Actor);
            var s3Moves = new PhysicalFirstMoveService(
                r.Db,
                s3Factory.Object,
                r.Services.GetRequiredService<IServiceScopeFactory>(),
                s3Current.Object,
                NullLogger<PhysicalFirstMoveService>.Instance,
                r.Services.GetRequiredService<IFileAccessContextResolver>(),
                r.Services.GetRequiredService<IAccessSnapshotStore>());

            await s3Moves.ExecuteAsync(
                new(true, r.Source.Id, r.Target.Id, r.Drive, 1, "Source-Renamed"),
                _ => { r.Source.ParentFolderId = r.Target.Id; r.Source.Name = "Source-Renamed"; return Task.CompletedTask; },
                default);

            var updated = await r.Db.Folders.AsNoTracking().SingleAsync(f => f.Id == r.Source.Id);
            Assert.Equal(r.Target.Id, updated.ParentFolderId);
            Assert.Equal("Source-Renamed", updated.Name);
        }
        else
        {
            await r.Moves.ExecuteAsync(r.Intent(true), _ => { r.Source.ParentFolderId = r.Target.Id; return Task.CompletedTask; }, default);
            Assert.Equal("target", r.Storage.Items["source"].ParentId);
        }
    }
}
