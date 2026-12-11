using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;
using CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Files;

public sealed class FolderSharingTests
{
    [Theory]
    [InlineData("Employee")]
    [InlineData("DepartmentAdmin")]
    public async Task OwnerCanShareListUpdateAndRevokeOrdinaryFolder(string actorRole)
    {
        using var db = TestDbContextFactory.Create(); var fixture = new FileMutationFixture(db);
        fixture.Roles.Clear(); fixture.Roles.Add(actorRole);
        var tenant = fixture.User.TenantId!.Value;
        var folder = new Folder { TenantId = tenant, Name = "Work", OwnerId = fixture.User.Id,
            DriveOwnerId = fixture.User.Id, DriveKind = DriveKind.Personal };
        var recipient = new User(tenant, Guid.NewGuid(), "colleague@example.test", "Colleague", "", null);
        db.Folders.Add(folder); db.Users.Add(recipient); await db.SaveChangesAsync();
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(fixture.User.Id, fixture.SessionId), tenant));
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(It.IsAny<ManageAccessCommand>(), It.IsAny<CancellationToken>()))
            .Returns((ManageAccessCommand c, CancellationToken ct) => fixture.Service.ManageAsync(c, ct));
        var handler = new ShareFolderCommandHandler(db, resolver.Object, sender.Object);
        var candidates = new GetShareCandidatesQueryHandler(db, resolver.Object);
        Assert.Equal(recipient.Id, Assert.Single((await candidates.Handle(new(folder.Id, "colleague", true), default)).Value!).Id);
        await handler.Handle(new(folder.Id, recipient.Email, "Viewer", null, null, "folder-share"), default);
        var child = new Folder { TenantId = tenant, Name = "Nested", ParentFolderId = folder.Id,
            OwnerId = fixture.User.Id, DriveOwnerId = fixture.User.Id, DriveKind = DriveKind.Personal };
        db.Folders.Add(child);
        var contents = Enumerable.Range(0, 5).Select(i => new FileEntry { TenantId = tenant, OwnerId = fixture.User.Id,
            DriveOwnerId = fixture.User.Id, DriveKind = DriveKind.Personal, FolderId = i < 3 ? folder.Id : child.Id,
            Name = $"document-{i}.txt", Lifecycle = FileLifecycle.Active }).ToArray();
        db.FileEntries.AddRange(contents); await db.SaveChangesAsync();
        var recipientResolver = new Mock<IFileAccessContextResolver>();
        recipientResolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(recipient.Id, Guid.NewGuid()), tenant));
        var sharedFiles = new GetSharedFilesQueryHandler(db, recipientResolver.Object);
        Assert.Equal(5, (await sharedFiles.Handle(new(), default)).Value!.Items.Count);
        Assert.Empty((await sharedFiles.Handle(new() { DirectOnly = true }, default)).Value!.Items);
        Assert.Equal(3, (await sharedFiles.Handle(new() { FolderId = folder.Id }, default)).Value!.Items.Count);
        Assert.Equal(2, (await sharedFiles.Handle(new() { FolderId = child.Id }, default)).Value!.Items.Count);
        var list = new GetFileSharesQueryHandler(db, resolver.Object);
        Assert.Equal("Viewer", Assert.Single((await list.Handle(new(folder.Id, true), default)).Value!).Role);
        Assert.Empty((await candidates.Handle(new(folder.Id, "colleague", true), default)).Value!);
        Assert.Empty(db.FileShares);
        await handler.Handle(new(folder.Id, recipient.Email, "Editor", null, null, "folder-update"), default);
        Assert.Equal(ResourceRole.Editor, (await db.ResourceGrants.SingleAsync()).Role);
        await handler.Handle(new(folder.Id, null, "Viewer", null, recipient.Id, "folder-revoke"), default);
        Assert.Empty(await db.ResourceGrants.ToArrayAsync());
        Assert.Empty((await sharedFiles.Handle(new(), default)).Value!.Items);
    }

    [Fact]
    public async Task NonOwnerAndForeignTenantCannotEnumerateFolderSharing()
    {
        using var db = TestDbContextFactory.Create(); var actor = Guid.NewGuid(); var tenant = Guid.NewGuid();
        var folder = new Folder { TenantId = tenant, DriveOwnerId = Guid.NewGuid(), DriveKind = DriveKind.Personal };
        db.Folders.Add(folder); await db.SaveChangesAsync();
        foreach (var context in new[] { new FileAccessContext(new(actor, Guid.NewGuid()), tenant),
            new FileAccessContext(new(folder.DriveOwnerId, Guid.NewGuid()), Guid.NewGuid()) })
            await Assert.ThrowsAsync<AuthorizationChangedException>(() => FolderSharing.RequireOwnerAsync(db, context, folder.Id, default));
    }

    [Fact]
    public async Task TenantAdminRecipientCannotReceiveAFolderGrant()
    {
        using var db = TestDbContextFactory.Create(); var fixture = new FileMutationFixture(db);
        var tenant = fixture.User.TenantId!.Value;
        var folder = new Folder { TenantId = tenant, DriveOwnerId = fixture.User.Id, DriveKind = DriveKind.Personal };
        var recipient = new User(tenant, null, "admin@example.test", "Admin", "", null);
        var role = new Role(Guid.NewGuid(), "TenantAdmin", "Admin");
        db.Folders.Add(folder); db.Users.Add(recipient); db.Roles.Add(role);
        db.UserRoles.Add(new UserRole(Guid.NewGuid(), recipient.Id, role.Id)); await db.SaveChangesAsync();
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(fixture.User.Id, fixture.SessionId), tenant));
        var sender = new Mock<ISender>();
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => new ShareFolderCommandHandler(db, resolver.Object, sender.Object)
            .Handle(new(folder.Id, recipient.Email, "Viewer", null, null, "deny"), default));
        sender.Verify(x => x.Send(It.IsAny<ManageAccessCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
