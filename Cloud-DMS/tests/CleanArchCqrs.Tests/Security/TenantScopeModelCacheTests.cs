using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetSystemAuditLogs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantAuditLogs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentAuditLogs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace CleanArchCqrs.Tests.Security;

public class TenantScopeModelCacheTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MySqlUsesCurrentContextParametersWithTheSameCachedModel(bool tenantFirst)
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(new MySqlConnectionStringBuilder { Server = "127.0.0.1", Database = "scope_translation_only" }.ConnectionString,
                new MySqlServerVersion(new Version(8, 4, 0))).Options;
        AppDbContext Open(string role, Guid? tenant)
        {
            var actor = new Mock<ICurrentUserService>(); actor.SetupGet(x => x.Role).Returns(role);
            actor.SetupGet(x => x.TenantId).Returns(tenant);
            return new AppDbContext(options, Mock.Of<IDateTimeProvider>(), actor.Object);
        }
        using var first = Open(tenantFirst ? "TenantAdmin" : "SystemAdmin", tenantFirst ? a : null);
        _ = first.Model;
        using var tenantA = Open("TenantAdmin", a); using var tenantB = Open("TenantAdmin", b);
        using var sys = Open("SystemAdmin", null);
        tenantA.Model.Should().BeSameAs(first.Model); tenantB.Model.Should().BeSameAs(first.Model);
        sys.Model.Should().BeSameAs(first.Model);
        var sqlA = tenantA.AuditLogs.ToQueryString(); var sqlB = tenantB.AuditLogs.ToQueryString();
        sqlA.Should().Contain(a.ToString()).And.NotContain(b.ToString());
        sqlB.Should().Contain(b.ToString()).And.NotContain(a.ToString());
        sys.AuditLogs.ToQueryString().Should().NotContain(a.ToString()).And.NotContain(b.ToString());
        sys.FileEntries.ToQueryString().Should().Contain("IsStoragePending");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider services = new ServiceCollection().AddEntityFrameworkInMemoryDatabase().BuildServiceProvider();
        private readonly DbContextOptions<AppDbContext> options;
        private readonly IDateTimeProvider clock = Mock.Of<IDateTimeProvider>();
        public Guid A { get; } = Guid.NewGuid();
        public Guid B { get; } = Guid.NewGuid();
        public Guid Dept { get; } = Guid.NewGuid();
        public User Sys { get; }
        public User TenantAdmin { get; }
        public User Lead { get; }
        public User Employee { get; }
        public Fixture(string? firstRole)
        {
            options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .UseInternalServiceProvider(services).Options;
            using var db = Open(firstRole, firstRole is null or "SystemAdmin" ? null : A);
            db.Database.EnsureCreated();
            db.Tenants.AddRange(new Tenant(A, "A", "A", 100), new Tenant(B, "B", "B", 100));
            db.Departments.Add(new Department { Id = Dept, TenantId = A, Code = "D", Name = "D" });
            User AddUser(string role, Guid? tenant, Guid? dept = null)
            {
                var user = new User { Id = Guid.NewGuid(), TenantId = tenant, DepartmentId = dept,
                    FirstName = role, LastName = "User", Email = Guid.NewGuid() + "@example.test", IsActive = true };
                var roleEntity = db.Roles.Local.FirstOrDefault(r => r.Name == role) ?? new Role(Guid.NewGuid(), role, role);
                if (db.Entry(roleEntity).State == EntityState.Detached) db.Roles.Add(roleEntity);
                db.Users.Add(user); db.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, roleEntity.Id));
                return user;
            }
            Sys = AddUser("SystemAdmin", null); TenantAdmin = AddUser("TenantAdmin", A);
            Lead = AddUser("DepartmentAdmin", A, Dept); Employee = AddUser("Employee", A, Dept);
            var otherEmployee = AddUser("Employee", B, Guid.NewGuid());
            var otherDepartment = AddUser("Employee", A, Guid.NewGuid());
            void Audit(string action, string entity, Guid? tenant, User user, Guid? dept = null) => db.AuditLogs.Add(new AuditLog
            { Id = Guid.NewGuid(), TenantId = tenant, DepartmentId = dept, UserId = user.Id, Action = action, EntityName = entity });
            Audit("TenantQuotaGranted", "Tenant", A, Sys);
            Audit("TenantQuotaReduced", "Tenant", B, Sys);
            Audit("UpdateOwnProfile", "User", null, Sys);
            Audit("Rename", "FileAccess", A, Sys);
            Audit("UpdateOwnProfile", "FileEntry", A, Sys); // Same action must not bypass a file resource boundary.
            Audit("Upload", "FileEntry", B, Sys);
            Audit("UpdateOwnProfile", "User", A, TenantAdmin);
            Audit("UpdateOwnProfile", "User", A, Lead, Dept);
            Audit("UpdateOwnProfile", "User", A, Employee, Dept);
            Audit("UpdateOwnProfile", "User", A, TenantAdmin, Dept); // Excluded from DepartmentAdmin visibility.
            Audit("UpdateOwnProfile", "User", A, otherDepartment, otherDepartment.DepartmentId);
            Audit("UpdateOwnProfile", "User", B, otherEmployee, otherEmployee.DepartmentId);
            foreach (var tenant in new[] { A, B })
                db.FileEntries.Add(new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = Sys.Id,
                    Name = "file", StorageKey = "object", ContentType = "application/zip" });
            db.FileEntries.Add(new FileEntry { Id = Guid.NewGuid(), TenantId = A, OwnerId = Sys.Id,
                Name = "pending", StorageKey = "pending", ContentType = "application/zip", IsStoragePending = true });
            db.SaveChanges();
        }
        public ICurrentUserService Actor(string? role, Guid? tenant, User? user = null)
        {
            var actor = new Mock<ICurrentUserService>();
            actor.SetupGet(x => x.Role).Returns(role); actor.SetupGet(x => x.TenantId).Returns(tenant);
            actor.SetupGet(x => x.DepartmentId).Returns(user?.DepartmentId); actor.SetupGet(x => x.UserId).Returns(user?.Id);
            actor.SetupGet(x => x.IsAuthenticated).Returns(user is not null);
            return actor.Object;
        }
        public AppDbContext Open(string? role, Guid? tenant, User? user = null) => new(options, clock, Actor(role, tenant, user));
        public void Dispose() => services.Dispose();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("SystemAdmin")]
    [InlineData("TenantAdmin")]
    [InlineData("DepartmentAdmin")]
    [InlineData("Employee")]
    public async Task SharedModelUsesEachCurrentTenantAndPreservesNonTenantFilters(string? firstRole)
    {
        using var f = new Fixture(firstRole);
        using var sys = f.Open("SystemAdmin", null, f.Sys);
        sys.FileEntries.Count().Should().Be(2); // Pending-file filter still applies to SystemAdmin.
        sys.FileEntries.IgnoreQueryFilters().Count().Should().Be(3);
        foreach (var tenant in new[] { f.A, f.B, f.A })
        {
            using var scoped = f.Open("TenantAdmin", tenant);
            scoped.Model.Should().BeSameAs(sys.Model);
            (await scoped.FileEntries.Select(x => x.TenantId).Distinct().ToListAsync()).Should().Equal(tenant);
            (await scoped.AuditLogs.Select(x => x.TenantId).Distinct().ToListAsync()).Should().OnlyContain(x => x == null || x == tenant);
        }
        using var background = f.Open(null, null);
        background.Model.Should().BeSameAs(sys.Model);
        background.AuditLogs.Count().Should().Be(12); // Existing explicitly unscoped worker behavior.
    }

    [Theory]
    [InlineData(null)]
    [InlineData("SystemAdmin")]
    [InlineData("TenantAdmin")]
    public async Task AuditHandlersRetainTheirRoleVisibilityAfterModelReuse(string? firstRole)
    {
        using var f = new Fixture(firstRole);
        using (var sys = f.Open("SystemAdmin", null, f.Sys))
        {
            var result = await new GetSystemAuditLogsQueryHandler(sys, f.Actor("SystemAdmin", null, f.Sys))
                .Handle(new(), default);
            result.Value!.Items.Select(x => x.Action).Should().BeEquivalentTo("TenantQuotaGranted", "TenantQuotaReduced", "UpdateOwnProfile");
            result.Value.Items.Single(x => x.Action == "UpdateOwnProfile").Actor.Should().Be("SystemAdmin User");
        }
        using (var tenant = f.Open("TenantAdmin", f.A, f.TenantAdmin))
        {
            var result = await new GetTenantAuditLogsQueryHandler(tenant, f.Actor("TenantAdmin", f.A, f.TenantAdmin))
                .Handle(new GetTenantAuditLogsQuery { TenantId = f.A }, default);
            result.Value!.Items.Should().HaveCount(5);
            result.Value.Items.Should().OnlyContain(x => x.TenantId == f.A && x.Actor != "SystemAdmin User");
        }
        using (var dept = f.Open("DepartmentAdmin", f.A, f.Lead))
        {
            var result = await new GetDepartmentAuditLogsQueryHandler(dept, f.Actor("DepartmentAdmin", f.A, f.Lead))
                .Handle(new GetDepartmentAuditLogsQuery { DepartmentId = f.Dept }, default);
            result.Value!.Items.Should().HaveCount(2);
            result.Value.Items.Select(x => x.Actor).Should().BeEquivalentTo("DepartmentAdmin User", "Employee User");
            var forbidden = await new GetSystemAuditLogsQueryHandler(dept, f.Actor("DepartmentAdmin", f.A, f.Lead))
                .Handle(new(), default);
            forbidden.IsFailure.Should().BeTrue();
        }
    }
}
