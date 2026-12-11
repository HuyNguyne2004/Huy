using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;
using CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Files;

public sealed class DepartmentSharedFolderSharingTests
{
    private sealed record Setup(AppDbContext Db, User Manager, User Peer, Department Department, Folder Handover,
        Folder Nested, Folder Ordinary, FileAccessContext Context, Mock<ISender> Sender,
        ShareFolderCommandHandler Share, GetFileSharesQueryHandler List, GetShareCandidatesQueryHandler Candidates) : IDisposable
    { public void Dispose() => Db.Dispose(); }

    private static async Task<Setup> Arrange()
    {
        var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Tenant", "TENANT", 0);
        var department = new Department(Guid.NewGuid(), tenant.Id, "Department", "DEPT");
        var manager = new User(tenant.Id, department.Id, "manager@example.test", "Manager", "", null);
        var peer = new User(tenant.Id, department.Id, "peer@example.test", "Peer", "", null);
        var departed = new User(tenant.Id, department.Id, "departed@example.test", "Departed", "", null) { IsActive = false };
        var role = new Role(Guid.NewGuid(), "DepartmentAdmin", "Department admin");
        db.Tenants.Add(tenant); db.Departments.Add(department); db.Users.AddRange(manager, peer, departed);
        db.Roles.Add(role); db.UserRoles.Add(new UserRole(Guid.NewGuid(), manager.Id, role.Id));
        var root = new Folder { TenantId = tenant.Id, DepartmentId = department.Id, Name = "[Bàn giao] Employee",
            OwnerId = departed.Id, DriveKind = DriveKind.DepartmentShared, DriveOwnerId = department.Id, IsPendingHandover = true };
        var nested = new Folder { TenantId = tenant.Id, DepartmentId = department.Id, Name = "Nested", OwnerId = departed.Id,
            ParentFolderId = root.Id, DriveKind = DriveKind.DepartmentShared, DriveOwnerId = department.Id };
        var ordinary = new Folder { TenantId = tenant.Id, DepartmentId = department.Id, Name = "Shared work", OwnerId = departed.Id,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = department.Id };
        db.Folders.AddRange(root, nested, ordinary); await db.SaveChangesAsync();
        var current = new Mock<ICurrentUserService>(); current.Setup(x => x.UserId).Returns(manager.Id);
        var fixture = new FileMutationFixture(db, manager, new HandoverLockGuard(db, current.Object));
        fixture.Roles.Clear(); fixture.Roles.Add("DepartmentAdmin");
        var context = new FileAccessContext(new(manager.Id, fixture.SessionId), tenant.Id);
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(context);
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(It.IsAny<ManageAccessCommand>(), It.IsAny<CancellationToken>()))
            .Returns((ManageAccessCommand command, CancellationToken ct) => fixture.Service.ManageAsync(command, ct));
        return new(db, manager, peer, department, root, nested, ordinary, context, sender,
            new(db, resolver.Object, sender.Object), new(db, resolver.Object), new(db, resolver.Object));
    }

    [Theory]
    [InlineData("handover")]
    [InlineData("nested")]
    [InlineData("ordinary")]
    public async Task SameDepartmentManager_CanReadCandidatesShareListAndRevoke_WithRealMutationAndHandoverGuard(string target)
    {
        using var s = await Arrange();
        var folder = target == "nested" ? s.Nested : target == "ordinary" ? s.Ordinary : s.Handover;
        Assert.Empty((await s.List.Handle(new(folder.Id, true), default)).Value!);
        Assert.Equal(s.Peer.Id, Assert.Single((await s.Candidates.Handle(new(folder.Id, "peer", true), default)).Value!).Id);
        await s.Share.Handle(new(folder.Id, s.Peer.Email, "Viewer", null, null, "share"), default);
        var grant = await s.Db.ResourceGrants.SingleAsync();
        Assert.Equal(folder.Id, grant.ResourceId); Assert.Equal(s.Peer.Id, grant.PrincipalId); Assert.Equal(ResourceRole.Viewer, grant.Role);
        Assert.Equal("Viewer", Assert.Single((await s.List.Handle(new(folder.Id, true), default)).Value!).Role);
        Assert.Empty((await s.Candidates.Handle(new(folder.Id, "peer", true), default)).Value!);
        Assert.True(s.Handover.IsPendingHandover);
        Assert.NotEqual(s.Manager.Id, folder.OwnerId);
        await s.Share.Handle(new(folder.Id, null, "Viewer", null, s.Peer.Id, "revoke"), default);
        Assert.Empty(s.Db.ResourceGrants);
        Assert.True(s.Handover.IsPendingHandover);
    }

    [Theory]
    [InlineData("other-department")]
    [InlineData("role-revoked")]
    [InlineData("inactive-manager")]
    [InlineData("foreign-tenant")]
    [InlineData("inactive-department")]
    [InlineData("viewer-recipient")]
    [InlineData("tenant-admin-mixed-role")]
    public async Task UnauthorizedActors_CannotEnumerateOrShareHandoverFolders(string change)
    {
        using var s = await Arrange();
        if (change == "other-department") s.Manager.DepartmentId = Guid.NewGuid();
        if (change == "role-revoked") s.Db.UserRoles.RemoveRange(s.Db.UserRoles.Where(r => r.UserId == s.Manager.Id));
        if (change == "inactive-manager") s.Manager.IsActive = false;
        if (change == "foreign-tenant") s.Handover.TenantId = Guid.NewGuid();
        if (change == "inactive-department") s.Department.IsActive = false;
        if (change == "viewer-recipient")
        {
            s.Db.UserRoles.RemoveRange(s.Db.UserRoles.Where(r => r.UserId == s.Manager.Id));
            s.Db.ResourceGrants.Add(new ResourceGrant { TenantId = s.Context.TenantId,
                ResourceKind = ResourceKind.Folder, ResourceId = s.Handover.Id,
                PrincipalKind = PrincipalKind.User, PrincipalId = s.Manager.Id, Role = ResourceRole.Viewer });
        }
        if (change == "tenant-admin-mixed-role")
        {
            var role = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant admin");
            s.Db.Roles.Add(role);
            s.Db.UserRoles.Add(new UserRole(Guid.NewGuid(), s.Manager.Id, role.Id));
        }
        await s.Db.SaveChangesAsync();
        var originalGrants = await s.Db.ResourceGrants.CountAsync();
        if (change == "tenant-admin-mixed-role")
        {
            Assert.Equal(FileSharingPolicy.TenantAdminExcluded, (await s.List.Handle(new(s.Handover.Id, true), default)).Error);
            Assert.Equal(FileSharingPolicy.TenantAdminExcluded, (await s.Candidates.Handle(new(s.Handover.Id, "peer", true), default)).Error);
        }
        else
        {
            await Assert.ThrowsAsync<AuthorizationChangedException>(() => s.List.Handle(new(s.Handover.Id, true), default));
            await Assert.ThrowsAsync<AuthorizationChangedException>(() => s.Candidates.Handle(new(s.Handover.Id, "peer", true), default));
        }
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => s.Share.Handle(new(s.Handover.Id, s.Peer.Email, "Viewer", null, null, "denied"), default));
        s.Sender.Verify(x => x.Send(It.IsAny<ManageAccessCommand>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(originalGrants, await s.Db.ResourceGrants.CountAsync());
    }
}
