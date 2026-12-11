using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Profile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Users;

public sealed class OrganizationInformationTests
{
    private static (AppDbContext Db, User Actor, Tenant Tenant, Department Department, Mock<ICurrentUserService> Current)
        Setup(bool department)
    {
        var db = TestDbContextFactory.Create();
        var tenant = new Tenant { Name = "Original tenant", Code = "TEN", StorageQuotaBytes = 12345 };
        var dept = new Department { TenantId = tenant.Id, Tenant = tenant, Name = "Original department", Code = "DEP", QuotaBytes = 600 };
        var other = new Tenant { Name = "Other tenant", Code = "OTHER" };
        db.Tenants.AddRange(tenant, other); db.Departments.Add(dept);
        db.Departments.Add(new Department { TenantId = tenant.Id, Name = "Other department", Code = "OTHER" });
        var actor = new User(tenant.Id, department ? dept.Id : null, "admin@example.test", "Admin", "Name", null);
        var role = new Role { Name = department ? "DepartmentAdmin" : "TenantAdmin" };
        actor.UserRoles.Add(new UserRole { UserId = actor.Id, User = actor, RoleId = role.Id, Role = role });
        db.Users.Add(actor); db.SaveChanges();
        var current = new Mock<ICurrentUserService>(); current.SetupGet(x => x.UserId).Returns(actor.Id);
        current.SetupGet(x => x.Role).Returns(role.Name);
        return (db, actor, tenant, dept, current);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task UpdatesOnlyOwnDisplayFieldsAndReadsThemBack(bool department)
    {
        var (db, actor, tenant, dept, current) = Setup(department);
        await using var cleanup = db;
        var result = await new UpdateOwnOrganizationInformationHandler(db, current.Object)
            .Handle(new(department, "  Updated name  ", "  New description  "), default);
        Assert.Equal(department ? dept.Id : tenant.Id, result.Id);
        Assert.Equal("Updated name", result.Name); Assert.Equal("New description", result.Description);
        Assert.Equal("TEN", tenant.Code); Assert.Equal("DEP", dept.Code);
        Assert.Equal(12345, tenant.StorageQuotaBytes); Assert.Equal(600, dept.QuotaBytes);
        Assert.Equal(1, actor.AuthorizationVersion);
        Assert.Equal("Other tenant", db.Tenants.Single(t => t.Code == "OTHER").Name);
        Assert.Equal("Other department", db.Departments.Single(d => d.Code == "OTHER").Name);
        Assert.Equal(result, await new GetOwnOrganizationInformationHandler(db, current.Object).Handle(new(department), default));
        var audit = Assert.Single(db.AuditLogs); Assert.Equal(actor.Id, audit.UserId);
        Assert.DoesNotContain("New description", audit.Details!);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task OptionalDescriptionCanBeCleared(bool department)
    {
        var (db, _, _, _, current) = Setup(department); await using var cleanup = db;
        var result = await new UpdateOwnOrganizationInformationHandler(db, current.Object).Handle(new(department, "Name", "   "), default);
        Assert.Null(result.Description);
    }

    [Theory]
    [InlineData(false, "DepartmentAdmin")] [InlineData(false, "Employee")]
    [InlineData(true, "TenantAdmin")] [InlineData(true, "SystemAdmin")]
    public async Task RejectsRoleOutsideOwnOrganizationType(bool department, string claimedRole)
    {
        var (db, _, tenant, dept, current) = Setup(department); await using var cleanup = db;
        current.SetupGet(x => x.Role).Returns(claimedRole);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => new UpdateOwnOrganizationInformationHandler(db, current.Object)
            .Handle(new(department, "Forbidden", null), default));
        Assert.Equal("Original tenant", tenant.Name); Assert.Equal("Original department", dept.Name);
        Assert.Empty(db.AuditLogs);
    }

    [Fact]
    public async Task RevokedLiveRoleCannotBeReplacedByStaleClaims()
    {
        var (db, actor, _, _, current) = Setup(true); await using var cleanup = db;
        db.UserRoles.RemoveRange(actor.UserRoles); actor.UserRoles.Clear(); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => new UpdateOwnOrganizationInformationHandler(db, current.Object)
            .Handle(new(true, "Forbidden", null), default));
    }

    [Fact]
    public async Task RejectsDepartmentMembershipFromAnotherTenant()
    {
        var (db, actor, _, _, current) = Setup(true); await using var cleanup = db;
        var other = new Department { TenantId = db.Tenants.Single(t => t.Code == "OTHER").Id, Name = "Foreign department", Code = "FOREIGN" };
        db.Departments.Add(other); actor.DepartmentId = other.Id; await db.SaveChangesAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => new UpdateOwnOrganizationInformationHandler(db, current.Object)
            .Handle(new(true, "Forbidden", null), default));
        Assert.Equal("Foreign department", other.Name);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task InactiveAccountCannotReadOrEdit(bool department)
    {
        var (db, actor, _, _, current) = Setup(department); await using var cleanup = db;
        actor.IsActive = false; await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => new GetOwnOrganizationInformationHandler(db, current.Object)
            .Handle(new(department), default));
    }

    [Theory] [InlineData(0, 0)] [InlineData(201, 0)] [InlineData(4, 501)]
    public async Task RejectsMissingNamesAndOversizedFields(int nameLength, int descriptionLength)
    {
        var result = await new UpdateOwnOrganizationInformationValidator().ValidateAsync(
            new UpdateOwnOrganizationInformationCommand(false, new string('n', nameLength), new string('d', descriptionLength)));
        Assert.False(result.IsValid);
    }
}
