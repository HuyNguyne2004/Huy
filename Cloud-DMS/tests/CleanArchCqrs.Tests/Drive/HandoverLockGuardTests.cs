using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Commands.MoveFile;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Application.Features.Files.Commands.ShareFile;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

/// <summary>
/// Tests for HandoverLockGuard and handler integration.
/// </summary>
public class HandoverLockGuardTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static User MakeUser(Guid id, Guid tenantId, string roleName = "Employee")
    {
        var user = new User(tenantId, null, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    private static (AppDbContext db, Guid userId, Guid tenantId) BuildDb()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        db.Users.Add(MakeUser(userId, tenantId));
        db.SaveChanges();
        return (db, userId, tenantId);
    }

    private static Folder MakeFolder(Guid tenantId, Guid ownerId, bool isPending = false, Guid? parentId = null)
        => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = Guid.NewGuid().ToString("N")[..8],
            DriveKind = DriveKind.Personal,
            DriveOwnerId = ownerId,
            IsPendingHandover = isPending,
            ParentFolderId = parentId,
            IsDeleted = false,
            OwnerId = ownerId
        };

    private static ICurrentUserService MockCurrentUser(Guid userId)
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(s => s.IsAuthenticated).Returns(true);
        m.Setup(s => s.UserId).Returns(userId);
        return m.Object;
    }

    // -----------------------------------------------------------------------
    //  Guard unit tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Guard_NullFolderId_Passes()
    {
        var (db, userId, _) = BuildDb();
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));

        var act = () => guard.EnsureNotLockedAsync(null, default);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Guard_NormalFolder_Passes()
    {
        var (db, userId, tenantId) = BuildDb();
        var folder = MakeFolder(tenantId, userId, isPending: false);
        db.Folders.Add(folder);
        db.SaveChanges();

        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var act = () => guard.EnsureNotLockedAsync(folder.Id, default);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Guard_PendingFolder_Throws()
    {
        var (db, userId, tenantId) = BuildDb();
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);
        db.SaveChanges();

        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));

        await guard.Invoking(g => g.EnsureNotLockedAsync(folder.Id, default))
            .Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(HandoverMessages.Locked);
    }

    [Fact]
    public async Task Guard_ChildOfPendingFolder_Throws()
    {
        var (db, userId, tenantId) = BuildDb();
        var parent = MakeFolder(tenantId, userId, isPending: true);
        var child = MakeFolder(tenantId, userId, isPending: false, parentId: parent.Id);
        db.Folders.AddRange(parent, child);
        db.SaveChanges();

        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));

        await guard.Invoking(g => g.EnsureNotLockedAsync(child.Id, default))
            .Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(HandoverMessages.Locked);
    }

    [Fact]
    public async Task Guard_GrandchildOfPendingFolder_Throws()
    {
        var (db, userId, tenantId) = BuildDb();
        var grandparent = MakeFolder(tenantId, userId, isPending: true);
        var parent = MakeFolder(tenantId, userId, isPending: false, parentId: grandparent.Id);
        var child = MakeFolder(tenantId, userId, isPending: false, parentId: parent.Id);
        db.Folders.AddRange(grandparent, parent, child);
        db.SaveChanges();

        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));

        await guard.Invoking(g => g.EnsureNotLockedAsync(child.Id, default))
            .Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: RenameFolder inside pending returns error
    // -----------------------------------------------------------------------

    [Fact]
    public async Task RenameFolder_InsidePending_ReturnsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);
        db.SaveChanges();

        var driveAccess = new DriveAccessService(MockCurrentUser(userId), db);
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var handler = new RenameFolderCommandHandler(db, driveAccess, guard, new CleanArchCqrs.Tests.Common.TestFolderStorageLifecycle(db), new CleanArchCqrs.Tests.Common.TestPhysicalFirstMoveService(db));

        var result = await handler.Handle(new Application.Features.Drive.Commands.RenameFolder.RenameFolderCommand(folder.Id, "NewName"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: MoveFile from pending folder returns error
    // -----------------------------------------------------------------------

    [Fact]
    public async Task MoveFile_FromPendingFolder_ReturnsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            FolderId = folder.Id,
            Name = "test.txt",
            StorageKey = "k",
            ContentType = "text/plain",
            SizeBytes = 1,
            Hash = "h",
            StorageProviderId = null,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId,
            IsDeleted = false
        };
        db.FileEntries.Add(file);
        db.SaveChanges();

        var driveAccess = new DriveAccessService(MockCurrentUser(userId), db);
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var handler = new MoveFileCommandHandler(db, driveAccess, guard, new CleanArchCqrs.Tests.Common.TestPhysicalFirstMoveService(db));

        var result = await handler.Handle(new MoveFileCommand(file.Id, null), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: MoveFile to pending destination returns error
    // -----------------------------------------------------------------------

    [Fact]
    public async Task MoveFile_ToPendingDestination_ReturnsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();
        var srcFolder = MakeFolder(tenantId, userId, isPending: false);
        var destFolder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.AddRange(srcFolder, destFolder);
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            FolderId = srcFolder.Id,
            Name = "test.txt",
            StorageKey = "k",
            ContentType = "text/plain",
            SizeBytes = 1,
            Hash = "h",
            StorageProviderId = null,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId,
            IsDeleted = false
        };
        db.FileEntries.Add(file);
        db.SaveChanges();

        var driveAccess = new DriveAccessService(MockCurrentUser(userId), db);
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var handler = new MoveFileCommandHandler(db, driveAccess, guard, new CleanArchCqrs.Tests.Common.TestPhysicalFirstMoveService(db));

        var result = await handler.Handle(new MoveFileCommand(file.Id, destFolder.Id), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: DeleteFile inside pending (via TrashFolder)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task TrashFolder_InsidePending_ReturnsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();
        var pendingParent = MakeFolder(tenantId, userId, isPending: true);
        var child = MakeFolder(tenantId, userId, isPending: false, parentId: pendingParent.Id);
        db.Folders.AddRange(pendingParent, child);
        db.SaveChanges();

        var driveAccess = new DriveAccessService(MockCurrentUser(userId), db);
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var trashSvc = new Mock<IDriveTrashService>();
        var currentUser = MockCurrentUser(userId);
        var handler = new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommandHandler(
            db, driveAccess, trashSvc.Object, currentUser, guard);

        var result = await handler.Handle(
            new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommand(child.Id), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: non-pending folder succeeds
    // -----------------------------------------------------------------------

    [Fact]
    public async Task RenameFolder_NormalFolder_Succeeds()
    {
        var (db, userId, tenantId) = BuildDb();
        var folder = MakeFolder(tenantId, userId, isPending: false);
        db.Folders.Add(folder);
        db.SaveChanges();

        var driveAccess = new DriveAccessService(MockCurrentUser(userId), db);
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var handler = new RenameFolderCommandHandler(db, driveAccess, guard, new CleanArchCqrs.Tests.Common.TestFolderStorageLifecycle(db), new CleanArchCqrs.Tests.Common.TestPhysicalFirstMoveService(db));

        var result = await handler.Handle(
            new Application.Features.Drive.Commands.RenameFolder.RenameFolderCommand(folder.Id, "NewValidName"), default);

        result.IsSuccess.Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    //  Handler integration: UploadFile to pending folder returns locked error
    // -----------------------------------------------------------------------

    [Fact]
    public async Task UploadFile_InsidePending_ReturnsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();

        // Add tenant (required by UploadFile handler)
        var tenant = new Tenant { Id = tenantId, Name = "T", Code = "T", IsActive = true };
        db.Tenants.Add(tenant);

        // Pending folder
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        currentUserMock.Setup(s => s.TenantId).Returns(tenantId);
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);

        var security = new FileReadFixture(db, currentUserMock);
        var driveAccess = new DriveAccessService(currentUserMock.Object, db);
        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));

        var virusScannerMock = new Mock<IVirusScannerService>();
        virusScannerMock.Setup(v => v.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(VirusScanResult.Clean());

        var handler = new UploadFileCommandHandler(
            db,
            new Mock<IStorageServiceFactory>().Object,
            virusScannerMock.Object,
            currentUserMock.Object,
            NullLogger<UploadFileCommandHandler>.Instance,
            new UploadAuthorization(db, security.Resolver, security.Snapshots, new FileAclQuery(db),
                security.Access, new AccessPolicyEvaluator(), driveAccess),
            new UploadQuota(db),
            new Mock<IAuthorizationMutationCoordinator>().Object,
            driveAccess,
            new QuotaPlacementService(db),
            new ExternalFolderService(db),
            guard, zipPackageBuilder: new CleanArchCqrs.Infrastructure.Archives.ZipPackageBuilder());

        var fileContent = new MemoryStream(new byte[] { 1, 2, 3 });
        var command = new UploadFileCommand
        {
            FileStream = fileContent,
            FileName = "test.txt",
            ContentType = "text/plain",
            FileSize = 3,
            FolderId = folder.Id
        };

        var result = await handler.Handle(command, default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: ShareFile in pending folder returns locked error
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ShareFile_InsidePending_ReturnsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();

        // Add recipient user
        var recipientId = Guid.NewGuid();
        db.Users.Add(MakeUser(recipientId, tenantId));

        // Pending folder with a file
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            FolderId = folder.Id,
            Name = "doc.pdf",
            StorageKey = "k",
            ContentType = "application/pdf",
            SizeBytes = 100,
            Hash = "h",
            StorageProviderId = null,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId,
            IsDeleted = false,
            Lifecycle = FileLifecycle.Active
        };
        db.FileEntries.Add(file);
        db.SaveChanges();

        // Mock resolver to return a context for userId
        var resolverMock = new Mock<IFileAccessContextResolver>();
        var actor = new ActorIdentity(userId, Guid.NewGuid());
        var context = new Application.Common.Models.Files.FileAccessContext(actor, tenantId);
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));
        var handler = new ShareFileCommandHandler(db, resolverMock.Object, Mock.Of<IFileAccessService>(), guard);

        var recipientUser = await db.Users.FindAsync(recipientId);
        var result = await handler.Handle(
            new ShareFileCommand(file.Id, recipientUser!.Email, "Viewer"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: DeleteFile (ChangeLifecycleAsync) in pending → BusinessRuleException
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DeleteFile_InsidePending_ThrowsLockedError()
    {
        var (db, userId, tenantId) = BuildDb();

        // Pending folder with a file
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            FolderId = folder.Id,
            Name = "doc.pdf",
            StorageKey = "k",
            ContentType = "application/pdf",
            SizeBytes = 100,
            Hash = "h",
            StorageProviderId = null,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId,
            IsDeleted = false,
            Lifecycle = FileLifecycle.Active
        };
        db.FileEntries.Add(file);
        db.SaveChanges();

        // Mock resolver for both receipt context and full context
        var resolverMock = new Mock<IFileAccessContextResolver>();
        var actor = new ActorIdentity(userId, Guid.NewGuid());
        var context = new Application.Common.Models.Files.FileAccessContext(actor, tenantId);
        resolverMock.Setup(r => r.ResolveContextForMutationReceiptAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var guard = new HandoverLockGuard(db, MockCurrentUser(userId));

        // Build FileMutationService with real guard and mock auth dependencies
        var snapshotsMock = new Mock<IAccessSnapshotStore>();
        var accessMock = new Mock<IFileAccessService>();
        var aclMock = new Mock<IFileAclQuery>();
        var evaluator = new AccessPolicyEvaluator();
        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        var quotaReleaseMock = new Mock<IQuotaReleaseWriter>();
        var storageFactoryMock = new Mock<IStorageServiceFactory>();
        var externalFolderMock = new Mock<IExternalFolderService>();

        var service = new FileMutationService(
            db, resolverMock.Object, snapshotsMock.Object,
            new FileAccessService(snapshotsMock.Object, new FileAclQuery(db), evaluator),
            new FileAclQuery(db), evaluator, coordinatorMock.Object,
            quotaReleaseMock.Object, storageFactoryMock.Object, externalFolderMock.Object,
            NullLogger<FileMutationService>.Instance, guard);

        Func<Task> act = () => service.ChangeLifecycleAsync(file.Id, FileLifecycle.Binned, Guid.NewGuid().ToString("N"), default);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Handler integration: DownloadFile in pending folder still succeeds (no guard)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DownloadFile_InsidePending_Succeeds()
    {
        var (db, userId, tenantId) = BuildDb();

        // Pending folder with a file
        var folder = MakeFolder(tenantId, userId, isPending: true);
        db.Folders.Add(folder);

        var providerId = Guid.NewGuid();
        var provider = new StorageProvider
        {
            Id = providerId,
            Name = "Local",
            Type = StorageProviderType.Local,
            IsActive = true
        };
        db.StorageProviders.Add(provider);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            FolderId = folder.Id,
            Name = "doc.pdf",
            StorageKey = "objects/test/doc.pdf",
            ContentType = "application/pdf",
            SizeBytes = 100,
            Hash = "h",
            StorageProviderId = providerId,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId,
            IsDeleted = false,
            Lifecycle = FileLifecycle.Active,
            DocumentVersion = 1
        };
        db.FileEntries.Add(file);

        var version = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = 1,
            ObjectKey = file.StorageKey,
            ProviderId = providerId,
            ContentType = "application/pdf",
            SizeBytes = 100,
            Hash = "h",
            ScanStatus = FileScanStatus.Clean
        };
        db.FileContentVersions.Add(version);
        db.SaveChanges();

        // Mock resolver and access service to allow read
        var resolverMock = new Mock<IFileAccessContextResolver>();
        var actor = new ActorIdentity(userId, Guid.NewGuid());
        var context = new Application.Common.Models.Files.FileAccessContext(actor, tenantId);
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var stamp = new AuthorizationStamp("gen1", PermissionNames.FileRead, actor.SessionId, 1, 1,
            Array.Empty<ScopeVersionStamp>(), new AuthorizationTarget("file", file.Id), 1);
        var grant = new Application.Common.Models.Files.FileAccessGrant(file.Id, 1, 1, stamp);
        var accessMock = new Mock<IFileAccessService>();
        accessMock.Setup(a => a.CheckAsync(It.IsAny<Application.Common.Models.Files.FileAccessContext>(),
                file.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(grant);

        // Mock storage to return a byte stream
        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.DownloadFileAsync(file.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(new byte[] { 1, 2, 3 }));
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var handler = new DownloadFileQueryHandler(db, factoryMock.Object,
            new Mock<IChunkAggregateReaderFactory>().Object, new Mock<IMinioBufferService>().Object,
            resolverMock.Object, accessMock.Object);

        var result = await handler.Handle(new DownloadFileQuery(file.Id), default);

        // Pending folder does NOT block download
        result.IsSuccess.Should().BeTrue();
        result.Value!.FileName.Should().Be(file.Name);
    }

    // -----------------------------------------------------------------------
    //  DepartmentAdmin handover deletion tests (Personal & DepartmentShared)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task TrashFolder_DepartmentAdmin_PersonalPendingHandover_AndNestedPending_Succeeds()
    {
        var db = TestDbContextFactory.Create();
        var deptAdminId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var deptAdmin = MakeUser(deptAdminId, tenantId, "DepartmentAdmin");
        deptAdmin.DepartmentId = deptId;
        db.Users.Add(deptAdmin);

        var outerHandover = MakeFolder(tenantId, deptAdminId, isPending: true);
        var nestedHandover = MakeFolder(tenantId, deptAdminId, isPending: true, parentId: outerHandover.Id);
        db.Folders.AddRange(outerHandover, nestedHandover);
        await db.SaveChangesAsync();

        var currentUser = MockCurrentUser(deptAdminId);
        var driveAccess = new DriveAccessService(currentUser, db);
        var guard = new HandoverLockGuard(db, currentUser);
        var trashSvc = new Mock<IDriveTrashService>();
        var handler = new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommandHandler(
            db, driveAccess, trashSvc.Object, currentUser, guard);

        var nestedResult = await handler.Handle(
            new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommand(nestedHandover.Id), default);
        var outerResult = await handler.Handle(
            new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommand(outerHandover.Id), default);

        nestedResult.IsSuccess.Should().BeTrue();
        outerResult.IsSuccess.Should().BeTrue();
        trashSvc.Verify(t => t.TrashFolderAsync(nestedHandover.Id, deptAdminId, It.IsAny<CancellationToken>()), Times.Once);
        trashSvc.Verify(t => t.TrashFolderAsync(outerHandover.Id, deptAdminId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TrashFolder_DepartmentAdmin_DepartmentSharedPendingHandover_Succeeds()
    {
        var db = TestDbContextFactory.Create();
        var deptAdminId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var deptAdmin = MakeUser(deptAdminId, tenantId, "DepartmentAdmin");
        deptAdmin.DepartmentId = deptId;
        db.Users.Add(deptAdmin);

        var sharedHandover = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DepartmentId = deptId,
            Name = "[Bàn giao] NV",
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            IsPendingHandover = true,
            ParentFolderId = null,
            OwnerId = Guid.NewGuid()
        };
        db.Folders.Add(sharedHandover);
        await db.SaveChangesAsync();

        var currentUser = MockCurrentUser(deptAdminId);
        var driveAccess = new DriveAccessService(currentUser, db);
        var guard = new HandoverLockGuard(db, currentUser);
        var trashSvc = new Mock<IDriveTrashService>();
        var handler = new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommandHandler(
            db, driveAccess, trashSvc.Object, currentUser, guard);

        var result = await handler.Handle(
            new Application.Features.Drive.Commands.TrashFolder.TrashFolderCommand(sharedHandover.Id), default);

        result.IsSuccess.Should().BeTrue();
        trashSvc.Verify(t => t.TrashFolderAsync(sharedHandover.Id, deptAdminId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Guard_DepartmentAdmin_PersonalPending_AllowsDelete_StillBlocksNonDeleteMutations()
    {
        var db = TestDbContextFactory.Create();
        var deptAdminId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var deptAdmin = MakeUser(deptAdminId, tenantId, "DepartmentAdmin");
        db.Users.Add(deptAdmin);

        var folder = MakeFolder(tenantId, deptAdminId, isPending: true);
        db.Folders.Add(folder);
        await db.SaveChangesAsync();

        var guard = new HandoverLockGuard(db, MockCurrentUser(deptAdminId));

        await guard.Invoking(g => g.EnsureNotLockedForDeleteAsync(folder.Id, default))
            .Should().NotThrowAsync();

        await guard.Invoking(g => g.EnsureNotLockedAsync(folder.Id, default))
            .Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(HandoverMessages.Locked);
    }
}
