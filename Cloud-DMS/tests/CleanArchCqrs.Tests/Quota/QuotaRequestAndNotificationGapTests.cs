using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.UpdateDepartmentEmployee;
using CleanArchCqrs.Application.Features.Notifications.Queries.GetMyNotifications;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Queries.GetMyPendingQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.GrantTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReduceTenantStorageQuota;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

public class QuotaRequestAndNotificationGapTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public async Task GetMyPendingQuotaRequest_ReturnsPendingWithApproverName_OrNullWhenNone()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "T1", "T1", 10 * Gb) { QuotaRequestFeatureEnabled = true };
        var approver = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, Email = "lead@t1.com", FirstName = "Trưởng", LastName = "Phòng", IsActive = true };
        var requester = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, Email = "nv@t1.com", FirstName = "Nhân", LastName = "Viên", IsActive = true };
        ctx.Tenants.Add(tenant);
        ctx.Users.AddRange(approver, requester);

        var approvedReq = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requester.Id,
            ApproverId = approver.Id,
            QuotaType = "Storage",
            CurrentQuotaBytes = 1 * Gb,
            RequestedAdditionalBytes = 1 * Gb,
            Reason = "Cũ",
            Status = QuotaRequestStatus.Approved,
            CreatedAt = DateTime.UtcNow.AddDays(-2)
        };
        ctx.QuotaRequests.Add(approvedReq);
        await ctx.SaveChangesAsync();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(c => c.UserId).Returns(requester.Id);
        currentUser.Setup(c => c.TenantId).Returns(tenant.Id);
        currentUser.Setup(c => c.Role).Returns(QuotaAccountRoles.Employee);

        var gate = new Mock<IQuotaFeatureGate>();
        gate.Setup(g => g.IsEnabledForCurrentUserAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var handler = new GetMyPendingQuotaRequestQueryHandler(ctx, currentUser.Object, gate.Object);

        // No pending yet
        var emptyRes = await handler.Handle(new GetMyPendingQuotaRequestQuery(), CancellationToken.None);
        emptyRes.IsSuccess.Should().BeTrue();
        emptyRes.Value.Should().BeNull();

        // Add pending request
        var pendingReq = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requester.Id,
            ApproverId = approver.Id,
            QuotaType = "Storage",
            CurrentQuotaBytes = 2 * Gb,
            RequestedAdditionalBytes = 3 * Gb,
            Reason = "Cần thêm cho dự án Q4",
            Status = QuotaRequestStatus.Pending,
            PendingUniquenessKey = QuotaRequest.BuildPendingUniquenessKey(requester.Id, "Storage"),
            CreatedAt = DateTime.UtcNow
        };
        ctx.QuotaRequests.Add(pendingReq);
        await ctx.SaveChangesAsync();

        var res = await handler.Handle(new GetMyPendingQuotaRequestQuery(), CancellationToken.None);
        res.IsSuccess.Should().BeTrue();
        res.Value.Should().NotBeNull();
        res.Value!.Id.Should().Be(pendingReq.Id);
        res.Value.Status.Should().Be(QuotaRequestStatus.Pending);
        res.Value.ApproverName.Should().Be("Trưởng Phòng");
    }

    [Fact]
    public async Task GetMyNotifications_MapsRelatedQuotaRequestId()
    {
        using var ctx = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        ctx.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(),
            RecipientUserId = userId,
            Channel = NotificationChannel.InApp,
            Type = NotificationType.QuotaRequest,
            Title = "Yêu cầu mới",
            Content = "Nội dung",
            RelatedQuotaRequestId = reqId,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(c => c.UserId).Returns(userId);

        var handler = new GetMyNotificationsQueryHandler(ctx, currentUser.Object);
        var result = await handler.Handle(new GetMyNotificationsQuery(1, 10), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().HaveCount(1);
        result.Value.Items.First().RelatedQuotaRequestId.Should().Be(reqId);
    }

    [Fact]
    public async Task GrantAndReduceTenantStorageQuota_RecordsAuditAndHistory_AndNotifiesTenantAdmins()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenantRole = new Role(Guid.NewGuid(), QuotaAccountRoles.TenantAdmin, "TA");
        var tenant = new Tenant(Guid.NewGuid(), "Org A", "ORGA", 10 * Gb);
        var ta = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, Email = "ta@orga.com", FirstName = "T", LastName = "A", IsActive = true };
        ctx.Roles.Add(tenantRole);
        ctx.Tenants.Add(tenant);
        ctx.Users.Add(ta);
        ctx.UserRoles.Add(new UserRole(Guid.NewGuid(), ta.Id, tenantRole.Id));
        await ctx.SaveChangesAsync();

        var sysUserId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(c => c.UserId).Returns(sysUserId);

        var allocMock = new Mock<IQuotaAllocationService>();
        allocMock.Setup(a => a.GrantAsync(QuotaOwnerKind.Tenant, tenant.Id, 5 * Gb, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(10 * Gb, 15 * Gb, Array.Empty<Guid>()));
        allocMock.Setup(a => a.ReduceAsync(QuotaOwnerKind.Tenant, tenant.Id, 3 * Gb, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(15 * Gb, 12 * Gb, Array.Empty<Guid>()));

        var extFolderMock = new Mock<CleanArchCqrs.Application.Features.Drive.Services.IExternalFolderService>();
        var factoryMock = new Mock<IStorageServiceFactory>();
        var notifierMock = new Mock<IQuotaAdjustmentNotifier>();

        var grantHandler = new GrantTenantStorageQuotaCommandHandler(
            ctx, allocMock.Object, extFolderMock.Object, factoryMock.Object,
            null, NullLogger<GrantTenantStorageQuotaCommandHandler>.Instance, currentUser.Object, notifierMock.Object);

        await grantHandler.Handle(new GrantTenantStorageQuotaCommand(tenant.Id, Guid.NewGuid(), 5 * Gb), CancellationToken.None);

        var reduceHandler = new ReduceTenantStorageQuotaCommandHandler(
            ctx, allocMock.Object, null, null, NullLogger<ReduceTenantStorageQuotaCommandHandler>.Instance, currentUser.Object, notifierMock.Object);

        await reduceHandler.Handle(new ReduceTenantStorageQuotaCommand(tenant.Id, 3 * Gb), CancellationToken.None);

        (await ctx.AuditLogs.CountAsync(a => a.Action == "TenantQuotaGranted" || a.Action == "TenantQuotaReduced")).Should().Be(2);
        (await ctx.QuotaHistories.CountAsync(h => h.AccountId == ta.Id && h.EventType == QuotaHistoryEventType.ManualAdjusted)).Should().Be(2);

        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(
            It.Is<QuotaAdjustmentNotification>(p => p.Scope == QuotaAdjustmentScope.Tenant && p.OldQuotaBytes == 10 * Gb && p.NewQuotaBytes == 15 * Gb),
            It.IsAny<CancellationToken>()), Times.Once);
        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(
            It.Is<QuotaAdjustmentNotification>(p => p.Scope == QuotaAdjustmentScope.Tenant && p.OldQuotaBytes == 15 * Gb && p.NewQuotaBytes == 12 * Gb),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AllocateDepartmentAndUserQuota_RecordsHistory_AndNotifiesTargets()
    {
        using var ctx = TestDbContextFactory.Create();
        var deptRole = new Role(Guid.NewGuid(), QuotaAccountRoles.DepartmentAdmin, "DA");
        var tenant = new Tenant(Guid.NewGuid(), "Org B", "ORGB", 50 * Gb);
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "HR", Code = "HR", QuotaBytes = 10 * Gb };
        var lead = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, Email = "lead@hr.com", FirstName = "L", LastName = "HR", IsActive = true };
        var emp = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, Email = "emp@hr.com", FirstName = "E", LastName = "HR", IsActive = true };
        var userQuota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = emp.Id, QuotaBytes = 2 * Gb, UsedBytes = 0 };
        ctx.Roles.Add(deptRole);
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.AddRange(lead, emp);
        ctx.UserRoles.Add(new UserRole(Guid.NewGuid(), lead.Id, deptRole.Id));
        ctx.UserStorageQuotas.Add(userQuota);
        await ctx.SaveChangesAsync();

        var actorMock = new Mock<ICurrentUserService>();
        actorMock.Setup(c => c.UserId).Returns(Guid.NewGuid());
        actorMock.Setup(c => c.Role).Returns(QuotaAccountRoles.TenantAdmin);
        actorMock.Setup(c => c.TenantId).Returns(tenant.Id);

        var allocMock = new Mock<IQuotaAllocationService>();
        allocMock.Setup(a => a.SetTotalAsync(QuotaOwnerKind.Department, dept.Id, 20 * Gb, It.IsAny<CancellationToken>()))
            .Callback(() => dept.QuotaBytes = 20 * Gb)
            .ReturnsAsync(new QuotaAllocationChange(10 * Gb, 20 * Gb, Array.Empty<Guid>()));
        allocMock.Setup(a => a.SetTotalAsync(QuotaOwnerKind.User, emp.Id, 4 * Gb, It.IsAny<CancellationToken>()))
            .Callback(() => userQuota.QuotaBytes = 4 * Gb)
            .ReturnsAsync(new QuotaAllocationChange(2 * Gb, 4 * Gb, Array.Empty<Guid>()));

        var lockMock = new Mock<IQuotaLockMonitor>();
        var notifierMock = new Mock<IQuotaAdjustmentNotifier>();

        var deptHandler = new AllocateDepartmentStorageQuotaCommandHandler(
            ctx, actorMock.Object, allocMock.Object, lockMock.Object, null, notifierMock.Object);
        var deptRes = await deptHandler.Handle(new AllocateDepartmentStorageQuotaCommand(tenant.Id, dept.Id, 20 * Gb), CancellationToken.None);
        deptRes.IsSuccess.Should().BeTrue();

        var userHandler = new AllocateUserStorageQuotaCommandHandler(
            ctx, actorMock.Object, allocMock.Object, lockMock.Object, NullLogger<AllocateUserStorageQuotaCommandHandler>.Instance, null, notifierMock.Object);
        var userRes = await userHandler.Handle(new AllocateUserStorageQuotaCommand(dept.Id, emp.Id, 4 * Gb), CancellationToken.None);
        userRes.IsSuccess.Should().BeTrue();

        (await ctx.QuotaHistories.AnyAsync(h => h.AccountId == lead.Id && h.EventType == QuotaHistoryEventType.ManualAdjusted)).Should().BeTrue();
        (await ctx.QuotaHistories.AnyAsync(h => h.AccountId == emp.Id && h.EventType == QuotaHistoryEventType.ManualAdjusted)).Should().BeTrue();

        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(
            It.Is<QuotaAdjustmentNotification>(p => p.Scope == QuotaAdjustmentScope.Department && p.TargetId == dept.Id && p.NewQuotaBytes == 20 * Gb),
            It.IsAny<CancellationToken>()), Times.Once);
        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(
            It.Is<QuotaAdjustmentNotification>(p => p.Scope == QuotaAdjustmentScope.User && p.TargetId == emp.Id && p.NewQuotaBytes == 4 * Gb),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateDepartmentEmployee_QuotaChanged_RecordsHistory_ReevaluatesLock_AndNotifiesUser()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Org C", "ORGC", 50 * Gb);
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Sales", Code = "SL", QuotaBytes = 20 * Gb, IsActive = true };
        var emp = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, Email = "emp@sl.com", FirstName = "Emp", LastName = "Sales", IsActive = true };
        var uq = new UserStorageQuota { Id = Guid.NewGuid(), UserId = emp.Id, QuotaBytes = 2 * Gb, UsedBytes = 0 };
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.Add(emp);
        ctx.UserStorageQuotas.Add(uq);
        await ctx.SaveChangesAsync();

        var leadId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(c => c.UserId).Returns(leadId);
        currentUser.Setup(c => c.Role).Returns(QuotaAccountRoles.DepartmentAdmin);
        currentUser.Setup(c => c.DepartmentId).Returns(dept.Id);

        var lockMock = new Mock<IQuotaLockMonitor>();
        var notifierMock = new Mock<IQuotaAdjustmentNotifier>();

        var handler = new UpdateDepartmentEmployeeCommandHandler(ctx, currentUser.Object, null, lockMock.Object, notifierMock.Object);
        var res = await handler.Handle(new UpdateDepartmentEmployeeCommand
        {
            DepartmentId = dept.Id,
            UserId = emp.Id,
            FirstName = "Emp",
            LastName = "Sales",
            IsActive = true,
            StorageQuotaBytes = 6 * Gb
        }, CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await ctx.QuotaHistories.AnyAsync(h => h.AccountId == emp.Id && h.EventType == QuotaHistoryEventType.ManualAdjusted && h.OldQuotaBytes == 2 * Gb && h.NewQuotaBytes == 6 * Gb)).Should().BeTrue();
        lockMock.Verify(l => l.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()), Times.Once);
        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(
            It.Is<QuotaAdjustmentNotification>(p => p.Scope == QuotaAdjustmentScope.User && p.TargetId == emp.Id && p.OldQuotaBytes == 2 * Gb && p.NewQuotaBytes == 6 * Gb),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AllocateDepartmentSharedQuota_NotifiesOnlyWhenAdjustedByUpperRole()
    {
        using var ctx = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Org D", "ORGD", 50 * Gb);
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", QuotaBytes = 20 * Gb, SharedQuotaBytes = 2 * Gb };
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        await ctx.SaveChangesAsync();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(c => c.UserId).Returns(Guid.NewGuid());
        currentUser.Setup(c => c.TenantId).Returns(tenant.Id);
        currentUser.Setup(c => c.DepartmentId).Returns(dept.Id);

        var allocMock = new Mock<IQuotaAllocationService>();
        allocMock.Setup(a => a.SetTotalAsync(QuotaOwnerKind.DepartmentShared, dept.Id, It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(2 * Gb, 5 * Gb, Array.Empty<Guid>()));

        var placementMock = new Mock<IQuotaPlacementService>();
        var notifierMock = new Mock<IQuotaAdjustmentNotifier>();

        var handler = new AllocateDepartmentSharedQuotaCommandHandler(
            ctx, currentUser.Object, allocMock.Object, placementMock.Object, null, null, notifierMock.Object);

        // Caller = DepartmentAdmin -> should NOT trigger notifier
        currentUser.Setup(c => c.Role).Returns(QuotaAccountRoles.DepartmentAdmin);
        var resDa = await handler.Handle(new AllocateDepartmentSharedQuotaCommand(dept.Id, 5 * Gb), CancellationToken.None);
        resDa.IsSuccess.Should().BeTrue();
        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(It.IsAny<QuotaAdjustmentNotification>(), It.IsAny<CancellationToken>()), Times.Never);

        // Caller = TenantAdmin -> should notify DepartmentAdmin
        currentUser.Setup(c => c.Role).Returns(QuotaAccountRoles.TenantAdmin);
        var resTa = await handler.Handle(new AllocateDepartmentSharedQuotaCommand(dept.Id, 6 * Gb), CancellationToken.None);
        resTa.IsSuccess.Should().BeTrue();
        notifierMock.Verify(n => n.NotifyQuotaAdjustedAsync(
            It.Is<QuotaAdjustmentNotification>(p => p.Scope == QuotaAdjustmentScope.DepartmentShared && p.TargetId == dept.Id),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
