using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Queries.GetSharedChildren;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using MediatR;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;

namespace CleanArchCqrs.Tests.Drive;

public class SharedFolderBrowsingTests
{
    [Fact]
    public async Task DepartmentAdminFolderIsBrowsableByEmployeeUsingProductionSnapshotStore()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Test", "test", 1000);
        var departmentId = Guid.NewGuid();
        var owner = new User(tenant.Id, departmentId, "owner@example.test", "Owner", "", null);
        var reader = new User(tenant.Id, departmentId, "reader@example.test", "Reader", "", null);
        var ownerRole = new Role { Name = "DepartmentAdmin" };
        var readerRole = new Role { Name = "Employee" };
        db.Tenants.Add(tenant); db.Users.AddRange(owner, reader); db.Roles.AddRange(ownerRole, readerRole);
        db.UserRoles.AddRange(new UserRole { UserId = owner.Id, RoleId = ownerRole.Id },
            new UserRole { UserId = reader.Id, RoleId = readerRole.Id });
        var root = new Folder { TenantId = tenant.Id, OwnerId = owner.Id, DriveOwnerId = owner.Id,
            DepartmentId = departmentId, DriveKind = DriveKind.Personal, Name = "Work" };
        var nested = new Folder { TenantId = tenant.Id, OwnerId = owner.Id, DriveOwnerId = owner.Id,
            DriveKind = DriveKind.Personal, Name = "Nested", ParentFolderId = root.Id };
        db.Folders.AddRange(root, nested);
        var file = new FileEntry { TenantId = tenant.Id, OwnerId = owner.Id, FolderId = root.Id, Name = "Document.txt" };
        db.FileEntries.Add(file);
        var grant = new ResourceGrant { TenantId = tenant.Id, ResourceKind = ResourceKind.Folder,
            ResourceId = root.Id, PrincipalKind = PrincipalKind.User, PrincipalId = reader.Id, Role = ResourceRole.Viewer };
        db.ResourceGrants.Add(grant); await db.SaveChangesAsync();

        var sessionId = Guid.NewGuid();
        var blocked = false;
        var unavailable = false;
        var generation = "test-generation";
        var permissions = new[] { PermissionNames.FileRead };
        var redis = new Mock<ISecurityRedis>();
        redis.Setup(r => r.ExecuteAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => JsonSerializer.Serialize(new
            {
                securityReady = !unavailable, snapshotsComplete = true, generation,
                serverTimeUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                userJson = JsonSerializer.Serialize(new { userId = reader.Id, tenantId = tenant.Id, departmentId,
                    isActive = true, version = 1, roles = new[] { "Employee" }, permissions, complete = true }),
                sessionJson = JsonSerializer.Serialize(new { userId = reader.Id, active = true, blocked,
                    absoluteExpiresAt = DateTimeOffset.UtcNow.AddHours(1), version = 1, sessionGeneration = 1, complete = true }),
                identityJson = JsonSerializer.Serialize(new { active = true, ready = true, identityVersion = 1, sessionGeneration = 1 }),
                scopesJson = JsonSerializer.Serialize(new[] { new { key = "dms:scope:global", version = 1, isUpdating = false, complete = true } }),
            }));
        var readiness = new Mock<ISecurityReadiness>();
        readiness.Setup(r => r.GetCurrentServerRunIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync("test-run");
        readiness.Setup(r => r.AssertReadyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => generation);
        // Use the real target validation and envelope parser, rather than an all-targets snapshot mock.
        var snapshots = new RedisAccessSnapshotStore(redis.Object, readiness.Object);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.UserId).Returns(reader.Id); current.SetupGet(c => c.SessionId).Returns(sessionId);
        current.SetupGet(c => c.IsAuthenticated).Returns(true);
        var resolver = new FileAccessContextResolver(current.Object, db, snapshots);
        var files = new GetSharedFilesQueryHandler(db, resolver);
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .Returns((GetSharedFilesQuery query, CancellationToken ct) => files.Handle(query, ct));
        var handler = new GetSharedChildrenQueryHandler(db, resolver, snapshots, new FileAclQuery(db), new AccessPolicyEvaluator(), sender.Object);

        var roots = (await handler.Handle(new(), default)).Value!;
        Assert.Equal(root.Id, Assert.Single(roots.Folders).Id); Assert.Empty(roots.Files.Items);
        var children = (await handler.Handle(new(root.Id), default)).Value!;
        Assert.Equal(nested.Id, Assert.Single(children.Folders).Id);
        Assert.Equal(file.Id, Assert.Single(children.Files.Items).Id);
        redis.Verify(r => r.ExecuteAsync("evaluate-access", It.IsAny<IReadOnlyList<string>>(),
            It.Is<IReadOnlyList<string>>(args => args[2] != "none" || args[3] != ""), It.IsAny<CancellationToken>()), Times.Never);

        // Missing permissions or invalid security state must still deny access.
        permissions = [];
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => handler.Handle(new(), default));
        permissions = [PermissionNames.FileRead];
        blocked = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(new(), default));
        blocked = false; unavailable = true;
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => handler.Handle(new(), default));
        unavailable = false;

        // A generation change while the nested query runs must reject the response.
        sender.Setup(s => s.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .Callback(() => generation = "new-generation")
            .ReturnsAsync(Result<SharedFileListDto>.Success(new([], 0, 1, 20)));
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => handler.Handle(new(), default));
        db.ResourceGrants.Remove(grant); await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Folders);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantedEmptyFolderAndDescendantsAreBrowsableButUnrelatedFoldersAreDenied(bool teamGrant)
    {
        using var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Test", "test", 1000);
        db.Tenants.Add(tenant);
        var owner = new User(tenant.Id, null, "owner@example.test", "Owner", "Test", null);
        var reader = new User(tenant.Id, null, "reader@example.test", "Reader", "Test", null);
        db.Users.AddRange(owner, reader);
        var root = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner.Id,
            DriveOwnerId = owner.Id, Name = "Shared" };
        var child = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner.Id,
            DriveOwnerId = owner.Id, Name = "Empty", ParentFolderId = root.Id };
        var privateFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner.Id,
            DriveOwnerId = owner.Id, Name = "Private" };
        db.Folders.AddRange(root, child, privateFolder);
        var principalId = reader.Id;
        if (teamGrant)
        {
            var team = new Team { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Readers" };
            db.Teams.Add(team);
            db.TeamMembers.Add(new TeamMember { Id = Guid.NewGuid(), TenantId = tenant.Id,
                TeamId = team.Id, UserId = reader.Id });
            principalId = team.Id;
        }
        var grant = new ResourceGrant { Id = Guid.NewGuid(), TenantId = tenant.Id,
            ResourceKind = ResourceKind.Folder, ResourceId = root.Id, PrincipalId = principalId,
            PrincipalKind = teamGrant ? PrincipalKind.Team : PrincipalKind.User, Role = ResourceRole.Viewer };
        db.ResourceGrants.Add(grant);
        await db.SaveChangesAsync();
        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.UserId).Returns(reader.Id);
        current.Setup(x => x.TenantId).Returns(tenant.Id);
        var security = new FileReadFixture(db, current);
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<SharedFileListDto>.Success(new([], 0, 1, 20)));
        var handler = new GetSharedChildrenQueryHandler(db, security.Resolver, security.Snapshots,
            new FileAclQuery(db), new AccessPolicyEvaluator(), sender.Object);

        var roots = await handler.Handle(new(), default);
        Assert.True(roots.IsSuccess);
        Assert.Equal(root.Id, Assert.Single(roots.Value!.Folders).Id);
        Assert.Null(roots.Value.Folders[0].ParentId);
        var children = await handler.Handle(new(root.Id), default);
        Assert.Equal(child.Id, Assert.Single(children.Value!.Folders).Id);
        Assert.Empty((await handler.Handle(new(child.Id), default)).Value!.Folders);
        Assert.False((await handler.Handle(new(privateFolder.Id), default)).IsSuccess);
        Assert.False((await handler.Handle(new(Guid.NewGuid()), default)).IsSuccess);
        Assert.False((await handler.Handle(new(null, 0), default)).IsSuccess);

        grant.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Folders);
        Assert.False((await handler.Handle(new(child.Id), default)).IsSuccess);
        grant.ExpiresAt = null;
        root.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.False((await handler.Handle(new(child.Id), default)).IsSuccess);
        root.IsDeleted = false;
        db.ResourceGrants.Remove(grant);
        await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Folders);

        db.ResourceGrants.Add(grant);
        await db.SaveChangesAsync();
        // A revoke while the nested file query runs must prevent folder metadata from being returned.
        sender.Setup(s => s.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .Callback(() => { db.ResourceGrants.Remove(grant); db.SaveChanges(); })
            .ReturnsAsync(Result<SharedFileListDto>.Success(new([], 0, 1, 20)));
        await Assert.ThrowsAsync<CleanArchCqrs.Application.Common.Exceptions.AuthorizationChangedException>(
            () => handler.Handle(new(root.Id), default));
    }
}
