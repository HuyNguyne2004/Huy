using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentStorageReport;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySqlConnector;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

public class DepartmentStorageReportTests
{
    [Theory]
    [InlineData("all", "newest")]
    [InlineData("docs", "size_desc")]
    public async Task QueriesCompileWithMySqlIncludingSearchAndCategoryAggregation(string category, string sort)
    {
        using var f = new Fixture();
        var reads = new EmptyReportReads();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(new MySqlConnectionStringBuilder { Server = "127.0.0.1", Database = "report_translation_only" }.ConnectionString,
                new MySqlServerVersion(new Version(8, 4, 0)))
            .AddInterceptors(new NoNetworkConnection(), reads).Options;
        using var mysql = new AppDbContext(options, Mock.Of<IDateTimeProvider>());
        var db = new Mock<IApplicationDbContext>();
        db.SetupGet(x => x.Departments).Returns(f.Db.Departments);
        db.SetupGet(x => x.Users).Returns(f.Db.Users);
        db.SetupGet(x => x.FileEntries).Returns(mysql.FileEntries);
        db.SetupGet(x => x.QuotaAllocations).Returns(mysql.QuotaAllocations);
        db.SetupGet(x => x.StorageProviders).Returns(mysql.StorageProviders);
        var result = await new GetDepartmentStorageReportQueryHandler(db.Object, f.Actor.Object)
            .Handle(new(f.Dept.Id, SearchTerm: "report%", OwnerId: f.Employee.Id, Category: category, SortOrder: sort), default);
        result.IsSuccess.Should().BeTrue(); result.Value!.Files.Should().BeEmpty();
        reads.Commands.Should().HaveCount(7);
        reads.Commands.Should().Contain(sql => sql.Contains("GROUP BY") && sql.Contains("CASE"));
    }

    private sealed class NoNetworkConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult.Suppress());
    }
    private sealed class EmptyReportReads : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            var table = new DataTable();
            if (command.CommandText.Contains("COUNT(*)") && !command.CommandText.Contains("GROUP BY"))
            { table.Columns.Add("Count", typeof(int)); table.Rows.Add(0); }
            else if (command.CommandText.Contains("SUM("))
            { table.Columns.Add("Sum", typeof(long)); table.Rows.Add(0L); }
            else for (var i = 0; i < 40; i++) table.Columns.Add("Column" + i, typeof(string));
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(table.CreateDataReader()));
        }
    }
    private sealed class Fixture : IDisposable
    {
        public AppDbContext Db { get; } = TestDbContextFactory.Create();
        public Tenant Tenant { get; } = new(Guid.NewGuid(), "Tenant", "TEN", 10000);
        public Department Dept { get; }
        public User Lead { get; }
        public User Employee { get; }
        public Mock<ICurrentUserService> Actor { get; } = new();
        public StorageProvider Provider { get; } = new() { Id = Guid.NewGuid(), Name = "Drive A", ConfigEncrypted = "" };
        public Fixture()
        {
            Dept = new() { Id = Guid.NewGuid(), TenantId = Tenant.Id, Name = "Department", Code = "DEP", QuotaBytes = 5000, UsedBytes = 1234 };
            Lead = new(Tenant.Id, Dept.Id, "lead@example.test", "Lead", "Admin", null) { IsActive = true };
            Employee = new(Tenant.Id, Dept.Id, "employee@example.test", "Employee", "One", null) { IsActive = true };
            var role = new Role { Id = Guid.NewGuid(), Name = "DepartmentAdmin" };
            Db.Tenants.Add(Tenant); Db.Departments.Add(Dept); Db.Users.AddRange(Lead, Employee); Db.Roles.Add(role);
            Db.UserRoles.Add(new UserRole { UserId = Lead.Id, RoleId = role.Id });
            Db.StorageProviders.Add(Provider); Db.SaveChanges();
            Actor.SetupGet(x => x.IsAuthenticated).Returns(true); Actor.SetupGet(x => x.UserId).Returns(Lead.Id);
            Actor.SetupGet(x => x.Role).Returns("DepartmentAdmin"); Actor.SetupGet(x => x.TenantId).Returns(Tenant.Id);
            Actor.SetupGet(x => x.DepartmentId).Returns(Dept.Id);
        }
        public FileEntry File(string name, long size, bool shared = true, User? owner = null)
        {
            owner ??= Employee;
            var file = new FileEntry { Id = Guid.NewGuid(), TenantId = Tenant.Id, DepartmentId = Dept.Id,
                OwningDepartmentId = Dept.Id, OwnerId = owner.Id, DriveKind = shared ? DriveKind.DepartmentShared : DriveKind.Personal,
                DriveOwnerId = shared ? Dept.Id : owner.Id, Name = name, SizeBytes = size, StorageKey = "object",
                StorageProviderId = Provider.Id, ContentType = "application/zip", ArchiveKind = "file", CreatedAt = DateTime.UtcNow };
            Db.FileEntries.Add(file); return file;
        }
        public Task<CleanArchCqrs.Application.Common.Models.Result<DepartmentStorageReportDto>> Run(int page = 1, int size = 20,
            Guid? owner = null, string category = "all", string sort = "newest")
            => new GetDepartmentStorageReportQueryHandler(Db, Actor.Object).Handle(new(Dept.Id, page, size, null, owner, category, sort), default);
        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public async Task TotalsCoverAllDepartmentFiles_WhileRowsPreservePrivacy_AndPaginationDoesNotChangeTotals()
    {
        using var f = new Fixture();
        for (var i = 0; i < 25; i++) f.File($"shared-{i}.txt", 10);
        for (var i = 0; i < 3; i++) f.File($"private-{i}.txt", 20, false);
        f.File("own.txt", 30, false, f.Lead);
        var foreign = f.File("foreign.txt", 900, false); foreign.TenantId = Guid.NewGuid();
        var other = f.File("other-dept.txt", 800); other.DriveOwnerId = Guid.NewGuid();
        f.File("deleted.txt", 100).IsDeleted = true;
        f.File("trash.txt", 100).Lifecycle = FileLifecycle.Binned;
        f.File("pending.txt", 100).IsStoragePending = true;
        f.Db.SaveChanges();

        var first = (await f.Run()).Value!; var second = (await f.Run(2)).Value!;
        first.Summary.ActiveFileCount.Should().Be(29); first.Summary.ActiveFileBytes.Should().Be(340);
        first.Summary.UsedBytes.Should().Be(1234); first.Summary.QuotaBytes.Should().Be(5000);
        first.Summary.AvailableBytes.Should().Be(3766);
        second.Summary.Should().BeEquivalentTo(first.Summary);
        first.TotalCount.Should().Be(26); first.Files.Should().HaveCount(20); second.Files.Should().HaveCount(6);
        first.HasMore.Should().BeTrue(); second.HasMore.Should().BeFalse();
        first.Files.Concat(second.Files).Should().NotContain(x => x.Name.StartsWith("private-"));
        first.Files.Concat(second.Files).Should().Contain(x => x.Name == "own.txt");
        first.Uploaders.Should().HaveCount(2);
    }

    [Fact]
    public async Task FiltersAndSortAreAppliedBeforePagination_AndDoNotChangeDepartmentTotals()
    {
        using var f = new Fixture();
        f.File("a.pdf", 10); f.File("b.pdf", 30); f.File("c.pdf", 20);
        f.File("image.jpg", 40); f.File("data.csv", 50); f.File("own.pdf", 60, false, f.Lead);
        var package = f.File("uploaded-folder.pdf", 70); package.ArchiveKind = "folder";
        f.Db.SaveChanges();
        var result = (await f.Run(page: 2, size: 1, owner: f.Employee.Id, category: "docs", sort: "size_desc")).Value!;
        result.Summary.ActiveFileCount.Should().Be(7); result.TotalCount.Should().Be(3);
        result.Files.Single().SizeBytes.Should().Be(20); result.HasMore.Should().BeTrue();
        result.CategoryCounts["docs"].Should().Be(3); result.CategoryCounts["media"].Should().Be(1);
        result.CategoryCounts["archive"].Should().Be(1); result.CategoryCounts["data"].Should().Be(1);
        result.CategoryCounts["all"].Should().Be(6);
    }

    [Fact]
    public async Task ZeroQuotaAndEmptyFiles_ReturnRealZeroAndAllocatedProvidersWithoutFabricatedCapacity()
    {
        using var f = new Fixture(); f.Dept.QuotaBytes = 0; f.Dept.UsedBytes = 0;
        var second = new StorageProvider { Id = Guid.NewGuid(), Name = "Drive B", ConfigEncrypted = "" };
        f.Db.StorageProviders.Add(second);
        foreach (var p in new[] { f.Provider, second })
            f.Db.QuotaAllocations.Add(new() { TenantId = f.Tenant.Id, OwnerKind = QuotaOwnerKind.Department,
                OwnerId = f.Dept.Id, StorageProviderId = p.Id, GrantedBytes = 100 });
        f.Db.SaveChanges();
        var result = (await f.Run()).Value!;
        result.Summary.ActiveFileCount.Should().Be(0); result.Summary.ActiveFileBytes.Should().Be(0);
        result.Summary.QuotaBytes.Should().Be(0); result.Summary.AvailableBytes.Should().Be(0);
        result.Summary.UsagePercentage.Should().Be(0); result.Summary.Providers.Should().HaveCount(2);
        result.Files.Should().BeEmpty(); result.TotalCount.Should().Be(0); result.HasMore.Should().BeFalse();
    }

    [Theory]
    [InlineData("foreign-tenant")]
    [InlineData("foreign-department")]
    [InlineData("employee")]
    [InlineData("revoked-role")]
    [InlineData("inactive")]
    [InlineData("unauthenticated")]
    public async Task DeniesCallersOutsideActiveDepartmentLeadership(string scenario)
    {
        using var f = new Fixture();
        if (scenario == "foreign-tenant") f.Actor.SetupGet(x => x.TenantId).Returns(Guid.NewGuid());
        if (scenario == "foreign-department") f.Actor.SetupGet(x => x.DepartmentId).Returns(Guid.NewGuid());
        if (scenario == "employee") f.Actor.SetupGet(x => x.Role).Returns("Employee");
        if (scenario == "revoked-role") f.Db.UserRoles.RemoveRange(f.Db.UserRoles);
        if (scenario == "inactive") f.Lead.IsActive = false;
        if (scenario == "unauthenticated") f.Actor.SetupGet(x => x.IsAuthenticated).Returns(false);
        f.Db.SaveChanges();
        (await f.Run()).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 20, "all", "newest")]
    [InlineData(1, 101, "all", "newest")]
    [InlineData(1, 20, "unknown", "newest")]
    [InlineData(1, 20, "all", "unknown")]
    public async Task InvalidFiltersAreRejected(int page, int size, string category, string sort)
    {
        using var f = new Fixture(); (await f.Run(page, size, category: category, sort: sort)).IsFailure.Should().BeTrue();
    }
}
