using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.ShareFile;
using CleanArchCqrs.Application.Features.Files.Commands.RevokeShare;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;
using CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Archives;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Files;

public sealed class HandoverFileSharingTests
{
    private sealed record Setup(AppDbContext Db, User Manager, User Peer, Department Department,
        Folder Root, FileEntry File, ShareFileCommandHandler Share, RevokeShareCommandHandler Revoke,
        GetFileSharesQueryHandler List, GetShareCandidatesQueryHandler Candidates) : IDisposable
    { public void Dispose() => Db.Dispose(); }

    private static async Task<Setup> Arrange(bool nested, bool foreignFile = false)
    {
        var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Tenant", "TENANT", 0);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Department", "DEPT");
        var manager = new User(tenant.Id, dept.Id, "manager@example.test", "Manager", "", null);
        var peer = new User(tenant.Id, dept.Id, "peer@example.test", "Peer", "", null);
        var departed = new User(tenant.Id, dept.Id, "departed@example.test", "Departed", "", null) { IsActive = false };
        var role = new Role(Guid.NewGuid(), "DepartmentAdmin", "Manager");
        db.Tenants.Add(tenant); db.Departments.Add(dept); db.Users.AddRange(manager, peer, departed);
        db.Roles.Add(role); db.UserRoles.Add(new UserRole(Guid.NewGuid(), manager.Id, role.Id));
        var root = new Folder { TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = departed.Id,
            Name = "[Bàn giao] Employee", DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id, IsPendingHandover = true };
        db.Folders.Add(root);
        var parent = root;
        if (nested)
        {
            // Two levels beneath the isolated root exercise ancestor traversal.
            for (var i = 0; i < 2; i++)
            {
                parent = new Folder { TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = departed.Id,
                    Name = $"Nested {i}", ParentFolderId = parent.Id, DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id };
                db.Folders.Add(parent);
            }
        }
        var file = new FileEntry { TenantId = foreignFile ? Guid.NewGuid() : tenant.Id, DepartmentId = dept.Id, OwnerId = departed.Id,
            FolderId = parent.Id, Name = "Document.txt", ContentType = "text/plain", Lifecycle = FileLifecycle.Active,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id };
        db.FileEntries.Add(file); await db.SaveChangesAsync();
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(new(manager.Id, Guid.NewGuid()), tenant.Id));
        var current = new Mock<ICurrentUserService>(); current.Setup(x => x.UserId).Returns(manager.Id);
        var access = Mock.Of<IFileAccessService>();
        return new(db, manager, peer, dept, root, file,
            new(db, resolver.Object, access, new HandoverLockGuard(db, current.Object)),
            new(db, resolver.Object, access), new(db, resolver.Object), new(db, resolver.Object));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagerCanListFindShareUpdateAndRevoke_WithoutChangingHandover(bool nested)
    {
        using var s = await Arrange(nested);
        var owner = s.File.OwnerId;
        var originalVersion = s.File.AuthorizationVersion;
        var listed = await s.List.Handle(new(s.File.Id), default);
        Assert.True(listed.IsSuccess, listed.Error); Assert.Empty(listed.Value!);
        var candidates = await s.Candidates.Handle(new(s.File.Id, "peer"), default);
        Assert.True(candidates.IsSuccess, candidates.Error);
        Assert.Equal(s.Peer.Id, Assert.Single(candidates.Value!).Id);
        var shared = await s.Share.Handle(new(s.File.Id, s.Peer.Email, "Viewer"), default);
        Assert.True(shared.IsSuccess, shared.Error);
        var grant = await s.Db.ResourceGrants.SingleAsync();
        Assert.Equal(s.File.Id, grant.ResourceId); Assert.Equal(ResourceKind.File, grant.ResourceKind);
        Assert.Equal(ResourceRole.Viewer, grant.Role); Assert.Equal(s.Peer.Id, grant.PrincipalId);
        Assert.True((await s.Db.FileShares.SingleAsync()).CanRead);
        Assert.False((await s.Db.FileShares.SingleAsync()).CanWrite);
        var recipientResolver = new Mock<IFileAccessContextResolver>();
        recipientResolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(new(s.Peer.Id, Guid.NewGuid()), s.File.TenantId));
        var received = new GetSharedFilesQueryHandler(s.Db, recipientResolver.Object);
        var receivedItem = Assert.Single((await received.Handle(new() { DirectOnly = true }, default)).Value!.Items);
        Assert.Equal(s.File.Id, receivedItem.Id); Assert.False(receivedItem.CanWrite); Assert.False(receivedItem.CanDelete);
        Assert.Equal("Viewer", receivedItem.PermissionLevel);
        Assert.True((await new GetFileSharesQueryHandler(s.Db, recipientResolver.Object)
            .Handle(new(s.File.Id), default)).IsFailure);
        Assert.True((await new GetShareCandidatesQueryHandler(s.Db, recipientResolver.Object)
            .Handle(new(s.File.Id, "manager"), default)).IsFailure);
        Assert.True((await new RevokeShareCommandHandler(s.Db, recipientResolver.Object, Mock.Of<IFileAccessService>())
            .Handle(new(s.File.Id, s.Peer.Id), default)).IsFailure);
        Assert.Equal(s.Peer.Id, Assert.Single((await s.List.Handle(new(s.File.Id), default)).Value!).RecipientId);
        Assert.Empty((await s.Candidates.Handle(new(s.File.Id, "peer"), default)).Value!);
        var expires = DateTimeOffset.UtcNow.AddDays(1);
        Assert.True((await s.Share.Handle(new(s.File.Id, s.Peer.Email, "Viewer", expires), default)).IsSuccess);
        Assert.Equal(expires, (await s.Db.ResourceGrants.SingleAsync()).ExpiresAt);
        Assert.Single(s.Db.FileShares);
        Assert.True((await s.Revoke.Handle(new(s.File.Id, s.Peer.Id), default)).IsSuccess);
        Assert.Empty(s.Db.ResourceGrants); Assert.Empty(s.Db.FileShares);
        Assert.Empty((await received.Handle(new() { DirectOnly = true }, default)).Value!.Items);
        Assert.Empty((await s.List.Handle(new(s.File.Id), default)).Value!);
        Assert.Equal(s.Peer.Id, Assert.Single((await s.Candidates.Handle(new(s.File.Id, "peer"), default)).Value!).Id);
        Assert.Equal(owner, s.File.OwnerId); Assert.True(s.Root.IsPendingHandover);
        Assert.Equal(originalVersion + 3, s.File.AuthorizationVersion);
        Assert.Equal(3, await s.Db.DocumentOutboxMessages.CountAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReceiverCanListAndExtractSharedFile_WithoutAccessToSiblings_AndRevocationBlocksDownload(
        bool nested, bool otherDepartment)
    {
        using var s = await Arrange(nested);
        if (otherDepartment)
        {
            var dept = new Department(Guid.NewGuid(), s.File.TenantId, "Other department", "OTHER");
            s.Db.Departments.Add(dept); s.Peer.DepartmentId = dept.Id;
        }
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Employee");
        s.Db.Roles.Add(employeeRole); s.Db.UserRoles.Add(new UserRole(Guid.NewGuid(), s.Peer.Id, employeeRole.Id));
        var expected = Encoding.UTF8.GetBytes("Shared from an isolated handover folder.");
        using var zipBuffer = new MemoryStream();
        using (var zip = new ZipArchive(zipBuffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry(s.File.Name, CompressionLevel.Fastest).Open();
            entry.Write(expected);
        }
        var zipBytes = zipBuffer.ToArray();
        var provider = new StorageProvider { Name = "Test drive", IsActive = true };
        s.Db.StorageProviders.Add(provider);
        s.File.ArchiveKind = "file"; s.File.SizeBytes = expected.Length;
        s.Db.FileContentVersions.Add(new FileContentVersion { TenantId = s.File.TenantId, FileId = s.File.Id,
            DocumentVersion = s.File.DocumentVersion, ProviderId = provider.Id, ObjectKey = "handover-file.zip",
            ScanStatus = FileScanStatus.Clean, ContentType = "application/zip", SizeBytes = zipBytes.Length });
        s.Db.ArchiveMembers.Add(new ArchiveMember { TenantId = s.File.TenantId, PackageFileId = s.File.Id,
            DocumentVersion = s.File.DocumentVersion, Name = s.File.Name, Path = s.File.Name, SizeBytes = expected.Length });
        var sibling = new FileEntry { TenantId = s.File.TenantId, DepartmentId = s.Department.Id,
            OwnerId = s.File.OwnerId, Name = "Unshared.txt", FolderId = s.File.FolderId,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = s.Department.Id };
        s.Db.FileEntries.Add(sibling);
        s.Db.FileContentVersions.Add(new FileContentVersion { TenantId = sibling.TenantId, FileId = sibling.Id,
            DocumentVersion = sibling.DocumentVersion, ScanStatus = FileScanStatus.Clean });
        await s.Db.SaveChangesAsync();
        Assert.True((await s.Share.Handle(new(s.File.Id, s.Peer.Email, "Viewer"), default)).IsSuccess);

        var actor = new ActorIdentity(s.Peer.Id, Guid.NewGuid());
        var context = new FileAccessContext(actor, s.File.TenantId);
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(context);
        var snapshots = new Mock<IAccessSnapshotStore>();
        snapshots.Setup(x => x.ReadAsync(actor, It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(new AccessEvaluationInput(
                new(s.Peer.Id, context.TenantId, s.Peer.DepartmentId, true, s.Peer.AuthorizationVersion,
                    new HashSet<string> { "Employee" }, new HashSet<string> { PermissionNames.FileRead,
                        PermissionNames.FileUpdate, PermissionNames.FileDelete, PermissionNames.FileShare }),
                new(actor.SessionId, actor.UserId, true, DateTimeOffset.UtcNow.AddHours(1), 1, true),
                null, [], [new("global", 0, false, true)], true, DateTimeOffset.UtcNow, "fixture", new("none", null))
                { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) }));
        var acl = new FileAclQuery(s.Db);
        var access = new FileAccessService(snapshots.Object, acl, new AccessPolicyEvaluator());
        var listing = new GetSharedFilesQueryHandler(s.Db, resolver.Object);
        var visible = Assert.Single((await listing.Handle(new() { DirectOnly = true }, default)).Value!.Items);
        Assert.Equal(s.File.Id, visible.Id); Assert.False(visible.CanWrite); Assert.False(visible.CanDelete);
        Assert.Empty((await acl.ResolveFolderAsync(context, s.Root.Id, DateTimeOffset.UtcNow, default))!.Grants);
        Assert.Null(await access.CheckAsync(context, sibling.Id, PermissionNames.FileRead, default));
        foreach (var action in new[] { PermissionNames.FileUpdate, PermissionNames.FileDelete, PermissionNames.FileShare })
            Assert.Null(await access.CheckAsync(context, s.File.Id, action, default));
        var proof = await access.CheckAsync(context, s.File.Id, PermissionNames.FileRead, default);
        Assert.NotNull(proof);

        var storage = new Mock<IStorageService>(MockBehavior.Strict);
        var ranged = storage.As<IRangeObjectStorage>();
        ranged.Setup(x => x.OpenRangeAsync("handover-file.zip", It.IsAny<long>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns((string key, long offset, long length, CancellationToken ct) =>
                Task.FromResult<Stream>(new MemoryStream(zipBytes.AsSpan((int)offset, (int)length).ToArray())));
        var factory = new Mock<IStorageServiceFactory>();
        factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(storage.Object);
        var handler = new DownloadFileQueryHandler(s.Db, factory.Object, Mock.Of<IChunkAggregateReaderFactory>(),
            Mock.Of<IMinioBufferService>(), resolver.Object, access, new ZipRangeExtractor());
        var downloaded = await handler.Handle(new(s.File.Id), default);
        Assert.True(downloaded.IsSuccess, downloaded.Error);
        Assert.Equal(s.File.Name, downloaded.Value!.FileName);
        await using (var stream = downloaded.Value.Stream)
        {
            using var bytes = new MemoryStream(); await stream.CopyToAsync(bytes);
            Assert.Equal(expected, bytes.ToArray());
        }
        storage.Verify(x => x.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        var calls = ranged.Invocations.Count;
        Assert.True(calls > 0);
        Assert.True((await s.Revoke.Handle(new(s.File.Id, s.Peer.Id), default)).IsSuccess);
        Assert.Empty((await listing.Handle(new() { DirectOnly = true }, default)).Value!.Items);
        Assert.Null(await access.CheckAsync(context, s.File.Id, PermissionNames.FileRead, default));
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => access.AssertStillValidAsync(context, [proof!], default));
        Assert.True((await handler.Handle(new(s.File.Id), default)).IsFailure);
        Assert.Equal(calls, ranged.Invocations.Count);
        Assert.True(s.Root.IsPendingHandover);
    }

    [Theory]
    [InlineData("other-department")]
    [InlineData("foreign-tenant")]
    [InlineData("inactive-manager")]
    [InlineData("inactive-department")]
    [InlineData("revoked-role")]
    [InlineData("viewer-recipient")]
    [InlineData("former-author")]
    [InlineData("tenant-admin-mixed-role")]
    [InlineData("system-admin")]
    [InlineData("inconsistent-department")]
    [InlineData("private-file-of-employee")]
    [InlineData("deleted")]
    [InlineData("binned")]
    public async Task UnauthorizedActorsCannotReadOrMutateSharing(string change)
    {
        using var s = await Arrange(nested: true, foreignFile: change == "foreign-tenant");
        // An existing direct recipient must survive an unauthorized revoke attempt.
        s.Db.ResourceGrants.Add(new ResourceGrant { TenantId = s.File.TenantId, ResourceKind = ResourceKind.File,
            ResourceId = s.File.Id, PrincipalKind = PrincipalKind.User, PrincipalId = s.Peer.Id, Role = ResourceRole.Viewer });
        s.Db.FileShares.Add(new CleanArchCqrs.Domain.Entities.FileShare { FileEntryId = s.File.Id,
            SharedWithUserId = s.Peer.Id, CanRead = true });
        if (change == "other-department") s.Manager.DepartmentId = Guid.NewGuid();
        if (change == "inactive-manager") s.Manager.IsActive = false;
        if (change == "inactive-department") s.Department.IsActive = false;
        if (change is "revoked-role" or "viewer-recipient" or "former-author" or "system-admin")
            s.Db.UserRoles.RemoveRange(s.Db.UserRoles.Where(r => r.UserId == s.Manager.Id));
        if (change is "viewer-recipient" or "former-author")
        {
            s.Db.ResourceGrants.Add(new ResourceGrant { TenantId = s.File.TenantId, ResourceKind = ResourceKind.Folder,
                ResourceId = s.Root.Id, PrincipalKind = PrincipalKind.User, PrincipalId = s.Manager.Id, Role = ResourceRole.Viewer });
            if (change == "former-author") s.File.OwnerId = s.Manager.Id;
        }
        if (change is "tenant-admin-mixed-role" or "system-admin")
        {
            var role = new Role(Guid.NewGuid(), change == "system-admin" ? "SystemAdmin" : "TenantAdmin", "Admin");
            s.Db.Roles.Add(role); s.Db.UserRoles.Add(new UserRole(Guid.NewGuid(), s.Manager.Id, role.Id));
        }
        if (change == "inconsistent-department") s.File.DepartmentId = Guid.NewGuid();
        if (change == "private-file-of-employee")
        {
            s.File.DriveKind = DriveKind.Personal; s.File.DriveOwnerId = s.File.OwnerId;
        }
        if (change == "deleted") s.File.IsDeleted = true;
        if (change == "binned") s.File.Lifecycle = FileLifecycle.Binned;
        await s.Db.SaveChangesAsync();
        var grants = await s.Db.ResourceGrants.CountAsync();
        var version = s.File.AuthorizationVersion;
        Assert.True((await s.List.Handle(new(s.File.Id), default)).IsFailure);
        Assert.True((await s.Candidates.Handle(new(s.File.Id, "peer"), default)).IsFailure);
        Assert.True((await s.Share.Handle(new(s.File.Id, s.Peer.Email, "Viewer"), default)).IsFailure);
        Assert.True((await s.Revoke.Handle(new(s.File.Id, s.Peer.Id), default)).IsFailure);
        Assert.Equal(grants, await s.Db.ResourceGrants.CountAsync()); Assert.Single(s.Db.FileShares);
        Assert.Equal(version, s.File.AuthorizationVersion); Assert.Empty(s.Db.DocumentOutboxMessages);
        Assert.True(s.Root.IsPendingHandover);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("foreign-tenant")]
    [InlineData("tenant-admin")]
    [InlineData("self")]
    public async Task ManagerStillCannotShareWithIneligibleRecipients(string change)
    {
        using var s = await Arrange(nested: true);
        if (change == "inactive") s.Peer.IsActive = false;
        if (change == "foreign-tenant") s.Peer.TenantId = Guid.NewGuid();
        if (change == "tenant-admin")
        {
            var role = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant admin");
            s.Db.Roles.Add(role); s.Db.UserRoles.Add(new UserRole(Guid.NewGuid(), s.Peer.Id, role.Id));
        }
        await s.Db.SaveChangesAsync();
        var email = change == "self" ? s.Manager.Email : s.Peer.Email;
        Assert.True((await s.Share.Handle(new(s.File.Id, email, "Viewer"), default)).IsFailure);
        Assert.Empty((await s.Candidates.Handle(new(s.File.Id, email), default)).Value!);
        Assert.Empty(s.Db.FileShares); Assert.Empty(s.Db.ResourceGrants); Assert.Empty(s.Db.DocumentOutboxMessages);
    }
}
