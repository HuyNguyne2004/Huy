using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class ConfirmHandoverReceiptTests
{
    private static User MakeUser(Guid id, Guid tenantId, string roleName = "DepartmentAdmin")
    {
        var user = new User(tenantId, null, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    private static (ConfirmHandoverReceiptCommandHandler handler, AppDbContext db, Guid userId, Guid tenantId)
        BuildSut(string roleName = "DepartmentAdmin")
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        db.Users.Add(MakeUser(userId, tenantId, roleName));
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db);

        var handler = new ConfirmHandoverReceiptCommandHandler(db, driveAccessService, currentUserMock.Object);

        return (handler, db, userId, tenantId);
    }

    // -----------------------------------------------------------------------
    // Happy path: folder giữ nguyên, IsPendingHandover tắt, audit được ghi
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_KeepsFolderIntact_ClearsPendingFlag_WritesAudit()
    {
        var (handler, db, userId, tenantId) = BuildSut();

        var handoverFolderId = Guid.NewGuid();
        var child1Id = Guid.NewGuid();
        var grandChildId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder
            {
                Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao] Lead",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                IsPendingHandover = true, ParentFolderId = null
            },
            new Folder
            {
                Id = child1Id, TenantId = tenantId, Name = "Báo cáo Q1",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = handoverFolderId
            },
            new Folder
            {
                Id = grandChildId, TenantId = tenantId, Name = "Sub",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = child1Id
            });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.FolderId.Should().Be(handoverFolderId);
        result.Value.FolderName.Should().Be("[Bàn giao] Lead");

        // Folder bàn giao vẫn còn, không bị xóa
        var handoverFolder = await db.Folders.FindAsync(handoverFolderId);
        handoverFolder.Should().NotBeNull();
        handoverFolder!.IsPendingHandover.Should().BeFalse();

        // Folder con giữ nguyên vị trí
        var c1 = await db.Folders.FindAsync(child1Id);
        c1!.ParentFolderId.Should().Be(handoverFolderId);

        // Grand-child không thay đổi
        var gc = await db.Folders.FindAsync(grandChildId);
        gc!.ParentFolderId.Should().Be(child1Id);

        // Audit log được ghi
        var audit = db.AuditLogs.FirstOrDefault(a => a.Action == "CONFIRM_HANDOVER_RECEIPT");
        audit.Should().NotBeNull();
        audit!.EntityId.Should().Be(handoverFolderId);
    }

    // -----------------------------------------------------------------------
    // NotOwner
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_NotOwner_Fails()
    {
        var (handler, db, _, tenantId) = BuildSut();

        var handoverFolderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao]",
            DriveKind = DriveKind.Personal, DriveOwnerId = Guid.NewGuid(),   // owner khác
            IsPendingHandover = true
        });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(HandoverMessages.NotOwner);
    }

    // -----------------------------------------------------------------------
    // NotPending
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_NotPending_Fails()
    {
        var (handler, db, userId, tenantId) = BuildSut();

        var handoverFolderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = handoverFolderId, TenantId = tenantId, Name = "Normal",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            IsPendingHandover = false
        });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(HandoverMessages.NotPending);
    }

    // -----------------------------------------------------------------------
    // @ears EARS-26 (v2.0.0): Thư mục bàn giao tại Kho chung bị từ chối xác nhận,
    // không thay đổi bất kỳ dữ liệu nào và không gọi provider.
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_DepartmentShared_Rejected_NoSideEffects()
    {
        var (handler, db, _, tenantId) = BuildSut();

        var deptId = Guid.NewGuid();
        var handoverFolderId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var recipientId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder
            {
                Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao] Dev A",
                DriveKind = DriveKind.DepartmentShared, DriveOwnerId = deptId, DepartmentId = deptId,
                IsPendingHandover = true, ParentFolderId = null
            },
            new Folder
            {
                Id = childId, TenantId = tenantId, Name = "Dự án X",
                DriveKind = DriveKind.DepartmentShared, DriveOwnerId = deptId, DepartmentId = deptId,
                ParentFolderId = handoverFolderId
            });
        db.ResourceGrants.Add(new ResourceGrant
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            ResourceKind = ResourceKind.Folder, ResourceId = handoverFolderId,
            PrincipalKind = PrincipalKind.User, PrincipalId = recipientId,
            Role = ResourceRole.Viewer
        });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(HandoverMessages.SharedNoConfirm);

        // Không side effect
        var folder = await db.Folders.FindAsync(handoverFolderId);
        folder.Should().NotBeNull();
        folder!.IsPendingHandover.Should().BeTrue();

        var child = await db.Folders.FindAsync(childId);
        child!.ParentFolderId.Should().Be(handoverFolderId);

        db.ResourceGrants.Count(g => g.ResourceId == handoverFolderId).Should().Be(1);
    }

    // @ears EARS-26: TenantAdmin cũng không có bước xác nhận tại Kho chung.
    [Fact]
    public async Task Confirm_DepartmentShared_RejectedForTenantAdmin()
    {
        var (handler, db, _, tenantId) = BuildSut(roleName: "TenantAdmin");

        var deptId = Guid.NewGuid();
        var handoverFolderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao] Tester",
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = deptId, DepartmentId = deptId,
            IsPendingHandover = true
        });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(HandoverMessages.SharedNoConfirm);
    }
}
