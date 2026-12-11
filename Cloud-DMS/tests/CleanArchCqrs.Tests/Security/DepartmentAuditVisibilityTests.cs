using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentAuditLogs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantAuditLogs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Security;

public sealed class DepartmentAuditVisibilityTests
{
    private sealed class Fixture : IDisposable
    {
        public readonly Infrastructure.Persistence.AppDbContext Db = TestDbContextFactory.Create();
        public readonly Tenant Tenant = new() { Name = "Own", Code = "OWN" }, ForeignTenant = new() { Name = "Foreign", Code = "FOREIGN" };
        public readonly Department Department, OtherDepartment;
        public readonly User Self, Employee;
        public readonly Mock<ICurrentUserService> Current = new();
        public readonly Guid SelfLog, EmployeeLog, BackgroundLog, TenantAdminLog, SystemAdminLog, OtherDepartmentLog;
        public Fixture()
        {
            Db.Tenants.AddRange(Tenant, ForeignTenant);
            Department = new() { TenantId = Tenant.Id, Name = "Own department", Code = "OWN" };
            OtherDepartment = new() { TenantId = Tenant.Id, Name = "Other department", Code = "OTHER" };
            Db.Departments.AddRange(Department, OtherDepartment);
            Self = Actor("manager", Tenant.Id, Department.Id, "DepartmentAdmin");
            Employee = Actor("employee", Tenant.Id, Department.Id, "Employee");
            SelfLog = Log(Self, "Manager activity", DateTime.UtcNow.AddMinutes(-10));
            EmployeeLog = Log(Employee, "Employee activity", DateTime.UtcNow.AddMinutes(-5));
            BackgroundLog = Log(null, "Department background", DateTime.UtcNow);
            TenantAdminLog = Log(Actor("tenant-admin", Tenant.Id, Department.Id, "TenantAdmin"), "SECRET tenant admin", DateTime.UtcNow.AddMinutes(1));
            SystemAdminLog = Log(Actor("system-admin", Tenant.Id, Department.Id, "SystemAdmin"), "SECRET system admin", DateTime.UtcNow.AddMinutes(1));
            Log(Actor("global", null, null, "SystemAdmin"), "SECRET global admin", DateTime.UtcNow.AddMinutes(1));
            Log(Actor("legacy", Tenant.Id, Department.Id, "Admin"), "SECRET legacy admin", DateTime.UtcNow.AddMinutes(1));
            Log(Actor("mixed", Tenant.Id, Department.Id, "DepartmentAdmin", "TenantAdmin"), "SECRET mixed higher role", DateTime.UtcNow.AddMinutes(1));
            OtherDepartmentLog = Log(Actor("other-dept", Tenant.Id, OtherDepartment.Id, "Employee"), "SECRET other department actor", DateTime.UtcNow.AddMinutes(1));
            Log(Actor("foreign", ForeignTenant.Id, Department.Id, "Employee"), "SECRET foreign tenant actor", DateTime.UtcNow.AddMinutes(1));
            Db.SaveChanges();
            Current.SetupGet(x => x.Role).Returns("DepartmentAdmin"); Current.SetupGet(x => x.TenantId).Returns(Tenant.Id);
            Current.SetupGet(x => x.DepartmentId).Returns(Department.Id); Current.SetupGet(x => x.UserId).Returns(Self.Id);
        }
        public User Actor(string name, Guid? tenant, Guid? department, params string[] roles)
        {
            var user = new User(tenant, department, name + "@example.test", name, "Actor", null);
            foreach (var roleName in roles)
            {
                var role = new Role { Name = roleName };
                user.UserRoles.Add(new UserRole { User = user, UserId = user.Id, Role = role, RoleId = role.Id });
            }
            Db.Users.Add(user); return user;
        }
        private Guid Log(User? actor, string details, DateTime time)
        {
            var log = new AuditLog { TenantId = Tenant.Id, DepartmentId = Department.Id, UserId = actor?.Id,
                Action = "AllocateQuota", Details = details, CreatedAt = time };
            Db.AuditLogs.Add(log); return log.Id;
        }
        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public async Task OnlyDepartmentLocalActorsAffectRowsCountsAndPagination()
    {
        using var f = new Fixture(); var handler = new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object);
        var first = await handler.Handle(new() { DepartmentId = f.Department.Id, PageSize = 1 }, default);
        Assert.Equal(3, first.Value!.TotalCount); Assert.Equal(3, first.Value.TotalPages);
        Assert.Equal(f.BackgroundLog, Assert.Single(first.Value.Items).Id);
        var last = await handler.Handle(new() { DepartmentId = f.Department.Id, PageSize = 1, PageNumber = 3 }, default);
        Assert.Equal(f.SelfLog, Assert.Single(last.Value!.Items).Id);
    }

    [Fact]
    public async Task SearchAndActionFiltersCannotRevealExcludedActors()
    {
        using var f = new Fixture();
        var result = await new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object)
            .Handle(new() { DepartmentId = f.Department.Id, SearchTerm = "SECRET", Action = "quota" }, default);
        Assert.Empty(result.Value!.Items); Assert.Equal(0, result.Value.TotalCount);
    }

    [Fact]
    public async Task LegacyAuditQueryAppliesTheSameActorRestrictions()
    {
        using var f = new Fixture();
        var result = await new GetAuditLogsQueryHandler(f.Db, f.Current.Object)
            .Handle(new() { TenantId = f.Tenant.Id, DepartmentId = f.Department.Id }, default);
        Assert.Equal(3, result.Value!.TotalCount);
        Assert.All(result.Value.Items, x => Assert.DoesNotContain("SECRET", x.Details));
    }

    [Fact]
    public async Task TenantWideAuditRouteCannotBypassDepartmentScope()
    {
        using var f = new Fixture();
        var result = await new GetTenantAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { TenantId = f.Tenant.Id }, default);
        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task RequestingAnotherDepartmentIsRejected()
    {
        using var f = new Fixture();
        var result = await new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { DepartmentId = f.OtherDepartment.Id }, default);
        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task TenantOrUnscopedBackgroundAndOtherDepartmentEventsAreNotIncluded()
    {
        using var f = new Fixture();
        f.Db.AuditLogs.AddRange(
            new AuditLog { TenantId = f.ForeignTenant.Id, DepartmentId = f.Department.Id, Action = "Automatic" },
            new AuditLog { TenantId = f.Tenant.Id, DepartmentId = null, Action = "Automatic" },
            new AuditLog { TenantId = null, DepartmentId = f.Department.Id, Action = "Automatic" },
            new AuditLog { TenantId = f.Tenant.Id, DepartmentId = f.OtherDepartment.Id, UserId = f.Employee.Id, Action = "Automatic" });
        await f.Db.SaveChangesAsync();
        var result = await new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { DepartmentId = f.Department.Id }, default);
        Assert.Equal(3, result.Value!.TotalCount);
    }

    [Fact]
    public async Task InactiveLocalEmployeeHistoryAndMembershipFallbackRemainAvailable()
    {
        using var f = new Fixture(); f.Employee.IsActive = false; await f.Db.SaveChangesAsync();
        f.Current.SetupGet(x => x.DepartmentId).Returns((Guid?)null);
        var result = await new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object).Handle(new() { DepartmentId = f.Department.Id }, default);
        Assert.Equal(3, result.Value!.TotalCount); Assert.Contains(result.Value.Items, x => x.Id == f.EmployeeLog);
    }

    [Fact]
    public async Task HigherLevelAuditScopesKeepTheirOwnPolicies()
    {
        using var f = new Fixture(); var handler = new GetDepartmentAuditLogsQueryHandler(f.Db, f.Current.Object);
        f.Current.SetupGet(x => x.Role).Returns("TenantAdmin");
        var tenant = await handler.Handle(new() { DepartmentId = f.Department.Id }, default);
        Assert.Contains(tenant.Value!.Items, x => x.Id == f.TenantAdminLog);
        Assert.Contains(tenant.Value.Items, x => x.Id == f.OtherDepartmentLog);
        Assert.DoesNotContain(tenant.Value.Items, x => x.Id == f.SystemAdminLog);
        f.Current.SetupGet(x => x.Role).Returns("SystemAdmin");
        var system = await handler.Handle(new() { DepartmentId = f.Department.Id }, default);
        Assert.Contains(system.Value!.Items, x => x.Id == f.SystemAdminLog);
    }
}
