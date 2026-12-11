using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

public class QuotaAdjustmentNotifierTests
{
    private readonly Mock<IEmailService> _emailMock = new();
    private readonly Mock<ILogger<QuotaAdjustmentNotifier>> _loggerMock = new();
    private readonly Mock<IHubContext<NotificationHub>> _hubMock = new();
    private readonly Mock<IHubClients> _clientsMock = new();
    private readonly Mock<IClientProxy> _clientProxyMock = new();

    private QuotaAdjustmentNotifier CreateNotifier(AppDbContext ctx, bool withHub = true)
    {
        if (withHub)
        {
            _hubMock.Setup(h => h.Clients).Returns(_clientsMock.Object);
            _clientsMock.Setup(c => c.User(It.IsAny<string>())).Returns(_clientProxyMock.Object);
            return new QuotaAdjustmentNotifier(ctx, _emailMock.Object, _loggerMock.Object, _hubMock.Object);
        }

        return new QuotaAdjustmentNotifier(ctx, _emailMock.Object, _loggerMock.Object, null);
    }

    private static void SeedRoles(AppDbContext ctx, out Role sysRole, out Role tenantRole, out Role deptRole, out Role empRole)
    {
        sysRole = new Role(Guid.NewGuid(), QuotaAccountRoles.SystemAdmin, "System");
        tenantRole = new Role(Guid.NewGuid(), QuotaAccountRoles.TenantAdmin, "Tenant");
        deptRole = new Role(Guid.NewGuid(), QuotaAccountRoles.DepartmentAdmin, "Dept");
        empRole = new Role(Guid.NewGuid(), QuotaAccountRoles.Employee, "Employee");
        ctx.Roles.AddRange(sysRole, tenantRole, deptRole, empRole);
    }

    [Fact]
    public async Task NotifyQuotaAdjusted_TenantIncrease_NotifiesActiveTenantAdminsOnly_SkipsActor_SendsEmailAndSignalR()
    {
        using var ctx = TestDbContextFactory.Create();
        SeedRoles(ctx, out _, out var tenantRole, out var deptRole, out _);

        var tenant = new Tenant(Guid.NewGuid(), "Công ty ABC", "ABC", 10L * 1024 * 1024 * 1024);
        var otherTenant = new Tenant(Guid.NewGuid(), "Công ty XYZ", "XYZ", 10L * 1024 * 1024 * 1024);
        ctx.Tenants.AddRange(tenant, otherTenant);

        var activeAdmin = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, Email = "ta@abc.com", FirstName = "Minh", LastName = "Admin", IsActive = true };
        var inactiveAdmin = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, Email = "ta-off@abc.com", FirstName = "Off", LastName = "Admin", IsActive = false };
        var deptAdmin = new User { Id = Guid.NewGuid(), TenantId = tenant.Id, Email = "da@abc.com", FirstName = "Dept", LastName = "Admin", IsActive = true };
        var otherTenantAdmin = new User { Id = Guid.NewGuid(), TenantId = otherTenant.Id, Email = "ta@xyz.com", FirstName = "Other", LastName = "Admin", IsActive = true };
        var actor = new User { Id = Guid.NewGuid(), TenantId = null, Email = "sys@dms.com", FirstName = "Sys", LastName = "Admin", IsActive = true };

        ctx.Users.AddRange(activeAdmin, inactiveAdmin, deptAdmin, otherTenantAdmin, actor);
        ctx.UserRoles.AddRange(
            new UserRole(Guid.NewGuid(), activeAdmin.Id, tenantRole.Id),
            new UserRole(Guid.NewGuid(), inactiveAdmin.Id, tenantRole.Id),
            new UserRole(Guid.NewGuid(), deptAdmin.Id, deptRole.Id),
            new UserRole(Guid.NewGuid(), otherTenantAdmin.Id, tenantRole.Id));
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx);
        const long gb = 1024L * 1024 * 1024;

        await notifier.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
            QuotaAdjustmentScope.Tenant,
            tenant.Id,
            tenant.Name,
            5 * gb,
            10 * gb,
            actor.Id,
            null,
            TenantId: tenant.Id,
            TenantName: tenant.Name));

        var notifications = await ctx.Notifications.ToListAsync();
        notifications.Should().HaveCount(1);
        notifications[0].RecipientUserId.Should().Be(activeAdmin.Id);
        notifications[0].Type.Should().Be(NotificationType.QuotaIncreased);
        notifications[0].Title.Should().Contain("Tăng quota tổ chức");
        notifications[0].Content.Should().Contain("5 GB").And.Contain("10 GB").And.Contain("Sys Admin");

        _emailMock.Verify(e => e.SendSystemNotificationAsync(
            activeAdmin.Email,
            "Minh Admin",
            It.Is<string>(t => t.Contains("Tăng quota tổ chức")),
            It.Is<string>(c => c.Contains("5 GB") && c.Contains("10 GB")),
            It.IsAny<CancellationToken>()), Times.Once);

        _clientsMock.Verify(c => c.User(activeAdmin.Id.ToString()), Times.Once);
        _clientProxyMock.Verify(c => c.SendCoreAsync(
            "ReceiveNotification",
            It.IsAny<object?[]>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifyQuotaAdjusted_DepartmentDecrease_NotifiesActiveDepartmentLeadsOnly()
    {
        using var ctx = TestDbContextFactory.Create();
        SeedRoles(ctx, out _, out _, out var deptRole, out var empRole);

        var tenantId = Guid.NewGuid();
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Phòng Kỹ Thuật", Code = "KT" };
        ctx.Departments.Add(dept);

        var lead = new User { Id = Guid.NewGuid(), TenantId = tenantId, DepartmentId = dept.Id, Email = "lead@kt.com", FirstName = "Trưởng", LastName = "Phòng", IsActive = true };
        var employee = new User { Id = Guid.NewGuid(), TenantId = tenantId, DepartmentId = dept.Id, Email = "emp@kt.com", FirstName = "Nhân", LastName = "Viên", IsActive = true };
        ctx.Users.AddRange(lead, employee);
        ctx.UserRoles.AddRange(
            new UserRole(Guid.NewGuid(), lead.Id, deptRole.Id),
            new UserRole(Guid.NewGuid(), employee.Id, empRole.Id));
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx, withHub: false);
        const long gb = 1024L * 1024 * 1024;

        await notifier.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
            QuotaAdjustmentScope.Department,
            dept.Id,
            dept.Name,
            8 * gb,
            4 * gb,
            Guid.NewGuid(),
            "Tenant Admin",
            DepartmentId: dept.Id,
            DepartmentName: dept.Name,
            TenantId: tenantId));

        var notifications = await ctx.Notifications.ToListAsync();
        notifications.Should().HaveCount(1);
        notifications[0].RecipientUserId.Should().Be(lead.Id);
        notifications[0].Type.Should().Be(NotificationType.QuotaDecreased);
        notifications[0].Title.Should().Contain("Giảm quota phòng ban");
        notifications[0].Content.Should().Contain("-4 GB");
    }

    [Fact]
    public async Task NotifyQuotaAdjusted_UserAdjustment_SkipsUnchangedOrSelf_AndNotifiesActiveTarget()
    {
        using var ctx = TestDbContextFactory.Create();
        var target = new User { Id = Guid.NewGuid(), Email = "u@dms.com", FirstName = "An", LastName = "Nguyễn", IsActive = true };
        ctx.Users.Add(target);
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx, withHub: false);
        const long gb = 1024L * 1024 * 1024;

        // Unchanged quota -> no notification
        await notifier.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
            QuotaAdjustmentScope.User, target.Id, target.FullName, 2 * gb, 2 * gb, Guid.NewGuid(), "Lead"));
        (await ctx.Notifications.CountAsync()).Should().Be(0);

        // Self adjustment -> skipped
        await notifier.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
            QuotaAdjustmentScope.User, target.Id, target.FullName, 2 * gb, 5 * gb, target.Id, "An Nguyễn"));
        (await ctx.Notifications.CountAsync()).Should().Be(0);

        // Adjusted by another actor -> creates QuotaIncreased notification
        await notifier.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
            QuotaAdjustmentScope.User, target.Id, target.FullName, 2 * gb, 5 * gb, Guid.NewGuid(), "Trưởng Phòng"));

        var notifications = await ctx.Notifications.ToListAsync();
        notifications.Should().HaveCount(1);
        notifications[0].Type.Should().Be(NotificationType.QuotaIncreased);
        notifications[0].Title.Should().Contain("Tăng quota cá nhân");
    }

    [Fact]
    public async Task NotifyQuotaAdjusted_DepartmentShared_NotifiesLeadOnly_ExcludesEmployees_AndSurvivesEmailError()
    {
        using var ctx = TestDbContextFactory.Create();
        SeedRoles(ctx, out _, out _, out var deptRole, out var empRole);

        var dept = new Department { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), Name = "Kinh Doanh", Code = "KD" };
        ctx.Departments.Add(dept);

        var lead = new User { Id = Guid.NewGuid(), TenantId = dept.TenantId, DepartmentId = dept.Id, Email = "lead@kd.com", FirstName = "Lead", LastName = "KD", IsActive = true };
        var emp = new User { Id = Guid.NewGuid(), TenantId = dept.TenantId, DepartmentId = dept.Id, Email = "emp@kd.com", FirstName = "Emp", LastName = "KD", IsActive = true };
        ctx.Users.AddRange(lead, emp);
        ctx.UserRoles.AddRange(
            new UserRole(Guid.NewGuid(), lead.Id, deptRole.Id),
            new UserRole(Guid.NewGuid(), emp.Id, empRole.Id));
        await ctx.SaveChangesAsync();

        _emailMock
            .Setup(e => e.SendSystemNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var notifier = CreateNotifier(ctx, withHub: false);
        const long gb = 1024L * 1024 * 1024;

        await notifier.Invoking(n => n.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
                QuotaAdjustmentScope.DepartmentShared,
                dept.Id,
                dept.Name,
                1 * gb,
                3 * gb,
                Guid.NewGuid(),
                "Tenant Admin")))
            .Should().NotThrowAsync();

        var notifications = await ctx.Notifications.ToListAsync();
        notifications.Should().HaveCount(1);
        notifications[0].RecipientUserId.Should().Be(lead.Id);
        notifications[0].Type.Should().Be(NotificationType.QuotaIncreased);
        notifications[0].Title.Should().Contain("kho chung");
    }
}
