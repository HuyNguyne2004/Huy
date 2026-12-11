using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentAuditLogs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantAuditLogs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Security;

public sealed class TenantAuditVisibilityTests
{
    private sealed class Fixture : IDisposable
    {
        public readonly Infrastructure.Persistence.AppDbContext Db = TestDbContextFactory.Create();
        public readonly Tenant Tenant = new() { Name = "Own", Code = "OWN" }, Other = new() { Name = "Other", Code = "OTHER" };
        public readonly Department Department;
        public readonly User Self;
        public readonly Mock<ICurrentUserService> Current = new();
        public readonly Guid OwnLog, ManagerLog;
        public Fixture()
        {
            Db.Tenants.AddRange(Tenant, Other);
            Department = new() { TenantId = Tenant.Id, Name = "Department", Code = "D" };
            Db.Departments.Add(Department);
            Self = Actor("self", Tenant.Id, "TenantAdmin");
            OwnLog = Log(Self, "Own activity", DateTime.UtcNow.AddMinutes(-10));
            ManagerLog = Log(Actor("manager", Tenant.Id, "DepartmentAdmin"), "Manager activity", DateTime.UtcNow.AddMinutes(-5));
            Log(Actor("system", null, "SystemAdmin"), "SECRET system activity", DateTime.UtcNow);
            Log(Actor("tenant-system", Tenant.Id, "SystemAdmin"), "SECRET tenant-scoped system activity", DateTime.UtcNow);
            Log(Actor("mixed", Tenant.Id, "DepartmentAdmin", "SystemAdmin"), "SECRET mixed-role activity", DateTime.UtcNow);
            Log(Actor("other-admin", Tenant.Id, "TenantAdmin"), "Other tenant admin activity", DateTime.UtcNow);
            Log(Actor("employee", Tenant.Id, "Employee"), "Employee activity", DateTime.UtcNow);
            Log(Actor("foreign", Other.Id, "DepartmentAdmin"), "SECRET foreign actor targeting tenant", DateTime.UtcNow);
            Log(null, "Tenant background activity", DateTime.UtcNow);
            Db.SaveChanges();
            Current.SetupGet(x => x.Role).Returns("TenantAdmin"); Current.SetupGet(x => x.TenantId).Returns(Tenant.Id);
            Current.SetupGet(x => x.UserId).Returns(Self.Id);
        }
        public User Actor(string name, Guid? tenant, params string[] roles)
        {
            var user = new User(tenant, tenant == Tenant.Id ? Department.Id : null, name + "@example.test", name, "Actor", null);
            foreach (var nameOfRole in roles)
            {
                var role = new Role { Name = nameOfRole };
                user.UserRoles.Add(new UserRole { User = user, UserId = user.Id, Role = role, RoleId = role.Id });
            }
            Db.Users.Add(user); return user;
        }
        public Guid Log(User? actor, string details, DateTime time)
        {
            var log = new AuditLog { TenantId = Tenant.Id, DepartmentId = Department.Id, UserId = actor?.Id,
                Action = "AllocateQuota", Details = details, CreatedAt = time };
            Db.AuditLogs.Add(log); return log.Id;
        }
        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public async Task TenantActivityIncludesAllLocalActorsExceptSystemAdminBeforePagination()
    {
        using var f = new Fixture(); var handler = new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object);
        var first = await handler.Handle(new() { TenantId = f.Tenant.Id, PageSize = 2, ExcludeFileUploads = false }, default);
        Assert.Equal(5, first.Value!.TotalCount); Assert.Equal(3, first.Value.TotalPages);
        Assert.Equal(2, first.Value.Items.Count);
        Assert.All(first.Value.Items, x => Assert.DoesNotContain("SECRET", x.Details));
        var second = await handler.Handle(new() { TenantId = f.Tenant.Id, PageSize = 2, PageNumber = 3, ExcludeFileUploads = false }, default);
        Assert.Equal(f.OwnLog, Assert.Single(second.Value!.Items).Id);
    }

    [Fact]
    public async Task SearchAndActionFiltersCannotExposeHiddenActors()
    {
        using var f = new Fixture();
        var result = await new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object)
            .Handle(new() { TenantId = f.Tenant.Id, SearchTerm = "SECRET", Action = "quota", ExcludeFileUploads = false }, default);
        Assert.True(result.IsSuccess); Assert.Empty(result.Value!.Items); Assert.Equal(0, result.Value.TotalCount);
    }

    [Fact]
    public async Task DepartmentAuditEndpointDoesNotBypassTenantAdminActorRestrictions()
    {
        using var f = new Fixture();
        var result = await new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object)
            .Handle(new() { DepartmentId = f.Department.Id }, default);
        Assert.Equal(5, result.Value!.TotalCount);
        Assert.Contains(result.Value.Items, x => x.Id == f.OwnLog);
        Assert.Contains(result.Value.Items, x => x.Id == f.ManagerLog);
        Assert.All(result.Value.Items, x => Assert.DoesNotContain("SECRET", x.Details));
    }

    [Fact]
    public async Task LegacyAuditQueryDoesNotBypassTenantAdminActorRestrictions()
    {
        using var f = new Fixture();
        var result = await new GetAuditLogsQueryHandler(f.Db, f.Current.Object)
            .Handle(new() { TenantId = f.Tenant.Id, ExcludeFileUploads = false }, default);
        Assert.Equal(5, result.Value!.TotalCount);
        Assert.Contains(result.Value.Items, x => x.Id == f.OwnLog);
        Assert.Contains(result.Value.Items, x => x.Id == f.ManagerLog);
        Assert.All(result.Value.Items, x => Assert.DoesNotContain("SECRET", x.Details));
    }

    [Fact]
    public async Task EmployeesAndOtherTenantAdminsRemainVisible()
    {
        using var f = new Fixture();
        var result = await new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { TenantId = f.Tenant.Id }, default);
        Assert.Contains(result.Value!.Items, x => x.Details == "Employee activity");
        Assert.Contains(result.Value.Items, x => x.Details == "Other tenant admin activity");
    }

    [Fact]
    public async Task SystemAdminSupportLookupKeepsExistingTenantWideVisibility()
    {
        using var f = new Fixture(); f.Current.SetupGet(x => x.Role).Returns("SystemAdmin");
        var result = await new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object)
            .Handle(new() { TenantId = f.Tenant.Id, ExcludeFileUploads = false }, default);
        Assert.Equal(9, result.Value!.TotalCount);
    }

    [Fact]
    public async Task InactiveTenantMemberHistoryIsRetained()
    {
        using var f = new Fixture(); var former = f.Actor("inactive", f.Tenant.Id, "Employee"); former.IsActive = false;
        var id = f.Log(former, "Past manager activity", DateTime.UtcNow); await f.Db.SaveChangesAsync();
        var result = await new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { TenantId = f.Tenant.Id }, default);
        Assert.Equal(6, result.Value!.TotalCount); Assert.Contains(result.Value.Items, x => x.Id == id);
    }
    [Fact]
    public async Task TenantScopedBackgroundEventsRemainVisibleButForeignAndGlobalEventsDoNot()
    {
        using var f = new Fixture();
        f.Db.AuditLogs.Add(new AuditLog { TenantId = f.Other.Id, Action = "Background", Details = "SECRET other tenant background" });
        f.Db.AuditLogs.Add(new AuditLog { TenantId = null, Action = "Background", Details = "SECRET global background" });
        // Even a local actor cannot make a foreign-tenant audit row visible.
        f.Db.AuditLogs.Add(new AuditLog { TenantId = f.Other.Id, UserId = f.Self.Id, Action = "Background", Details = "SECRET foreign target" });
        await f.Db.SaveChangesAsync();
        var result = await new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { TenantId = f.Tenant.Id }, default);
        Assert.Equal(5, result.Value!.TotalCount);
        Assert.Contains(result.Value.Items, x => x.Details == "Tenant background activity");
        Assert.All(result.Value.Items, x => Assert.DoesNotContain("SECRET", x.Details));
    }

}
