using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedByMeFiles;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using FileShare = CleanArchCqrs.Domain.Entities.FileShare;

namespace CleanArchCqrs.Tests.Files;

public class SharedByMeTests
{
    [Fact]
    public async Task ListsFoldersModernAndLegacyFilesWithoutFlatteningOrDuplicatingRecipients()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Test", "test", 1000);
        var owner = new User(tenant.Id, null, "owner@example.test", "Owner", "", null);
        var recipient = new User(tenant.Id, null, "reader@example.test", "Reader", "", null);
        db.Tenants.Add(tenant); db.Users.AddRange(owner, recipient);
        var folder = new Folder { TenantId = tenant.Id, DriveKind = DriveKind.Personal,
            DriveOwnerId = owner.Id, OwnerId = owner.Id, Name = "A Folder" };
        var file = new FileEntry { TenantId = tenant.Id, OwnerId = owner.Id, Name = "B Modern.zip", ArchiveKind = "folder" };
        var legacy = new FileEntry { TenantId = tenant.Id, OwnerId = owner.Id, Name = "C Legacy.txt" };
        var inherited = new FileEntry { TenantId = tenant.Id, OwnerId = owner.Id, FolderId = folder.Id, Name = "Inside.txt" };
        db.Folders.Add(folder); db.FileEntries.AddRange(file, legacy, inherited);
        var folderGrant = new ResourceGrant { TenantId = tenant.Id, ResourceKind = ResourceKind.Folder,
            ResourceId = folder.Id, PrincipalKind = PrincipalKind.User, PrincipalId = recipient.Id, Role = ResourceRole.Viewer };
        var fileGrant = new ResourceGrant { TenantId = tenant.Id, ResourceKind = ResourceKind.File,
            ResourceId = file.Id, PrincipalKind = PrincipalKind.User, PrincipalId = recipient.Id, Role = ResourceRole.Editor };
        db.ResourceGrants.AddRange(folderGrant, fileGrant);
        db.FileShares.AddRange(new FileShare { FileEntryId = file.Id, SharedWithUserId = recipient.Id, CanRead = true },
            new FileShare { FileEntryId = legacy.Id, SharedWithUserId = recipient.Id, CanRead = true });
        await db.SaveChangesAsync();
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(owner.Id, Guid.NewGuid()), tenant.Id));
        var handler = new GetSharedByMeFilesQueryHandler(db, resolver.Object);
        var all = (await handler.Handle(new() { SortBy = "name", SortDirection = "asc" }, default)).Value!;
        Assert.Equal(3, all.TotalCount);
        Assert.Equal("folder", all.Items[0].ResourceType);
        var modern = Assert.Single(all.Items, i => i.Id == file.Id);
        Assert.Equal("file", modern.ResourceType); Assert.Equal("folder", modern.ArchiveKind);
        Assert.Equal("Editor", Assert.Single(modern.Recipients).Role);
        Assert.DoesNotContain(all.Items, i => i.Id == inherited.Id);
        var page = (await handler.Handle(new() { PageSize = 1, PageNumber = 2, SortBy = "name", SortDirection = "asc" }, default)).Value!;
        Assert.Equal(file.Id, Assert.Single(page.Items).Id); Assert.True(page.HasMore); Assert.Equal(3, page.TotalCount);
        Assert.Equal(folder.Id, Assert.Single((await handler.Handle(new() { FileType = "folder", RecipientEmail = "reader" }, default)).Value!.Items).Id);
        Assert.Single((await handler.Handle(new() { SearchTerm = "Modern" }, default)).Value!.Items);
        Assert.Single((await handler.Handle(new() { FileType = "archive" }, default)).Value!.Items);

        // Revoking the folder and removing the compatibility row must not hide the modern file grant.
        db.ResourceGrants.Remove(folderGrant);
        db.FileShares.Remove(await db.FileShares.SingleAsync(s => s.FileEntryId == file.Id));
        await db.SaveChangesAsync();
        Assert.Equal(2, (await handler.Handle(new(), default)).Value!.TotalCount);
        var details = new GetFileSharesQueryHandler(db, resolver.Object);
        Assert.Equal("Editor", Assert.Single((await details.Handle(new(file.Id), default)).Value!).Role);
        fileGrant.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.Equal(legacy.Id, Assert.Single((await handler.Handle(new(), default)).Value!.Items).Id);
        legacy.IsDeleted = true; await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Items);
        legacy.IsDeleted = false; recipient.IsActive = false; await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Items);
        recipient.IsActive = true;
        var adminRole = new Role { Name = "TenantAdmin" };
        db.Roles.Add(adminRole);
        db.UserRoles.Add(new UserRole { UserId = recipient.Id, RoleId = adminRole.Id });
        await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Items);
        db.UserRoles.Add(new UserRole { UserId = owner.Id, RoleId = adminRole.Id });
        await db.SaveChangesAsync();
        Assert.False((await handler.Handle(new(), default)).IsSuccess);
    }

    [Fact]
    public async Task TeamGrantsRetainPrincipalIdentityAndForeignTenantAndNonOwnerResourcesAreExcluded()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Test", "test", 1000);
        var owner = new User(tenant.Id, null, "owner@example.test", "Owner", "", null);
        var other = new User(tenant.Id, null, "other@example.test", "Other", "", null);
        var team = new Team { TenantId = tenant.Id, Name = "Readers" };
        var owned = new FileEntry { TenantId = tenant.Id, OwnerId = owner.Id, Name = "Own.zip" };
        var foreign = new FileEntry { TenantId = Guid.NewGuid(), OwnerId = owner.Id, Name = "Foreign.zip" };
        var notOwned = new FileEntry { TenantId = tenant.Id, OwnerId = other.Id, Name = "Other.zip" };
        db.Tenants.Add(tenant); db.Users.AddRange(owner, other); db.Teams.Add(team); db.FileEntries.AddRange(owned, foreign, notOwned);
        foreach (var f in new[] { owned, foreign, notOwned })
            db.ResourceGrants.Add(new ResourceGrant { TenantId = tenant.Id, ResourceKind = ResourceKind.File,
                ResourceId = f.Id, PrincipalKind = PrincipalKind.Team, PrincipalId = team.Id, Role = ResourceRole.Viewer });
        await db.SaveChangesAsync();
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(owner.Id, Guid.NewGuid()), tenant.Id));
        var handler = new GetSharedByMeFilesQueryHandler(db, resolver.Object);
        var item = Assert.Single((await handler.Handle(new(), default)).Value!.Items);
        Assert.Equal(owned.Id, item.Id);
        var recipient = Assert.Single(item.Recipients);
        Assert.Equal("Team", recipient.PrincipalKind); Assert.Equal(team.Id, recipient.RecipientId);
        db.Teams.Remove(team); await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Items);
    }
}
