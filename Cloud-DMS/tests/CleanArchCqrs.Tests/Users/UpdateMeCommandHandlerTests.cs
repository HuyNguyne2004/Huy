using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Users.Commands.UpdateMe;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using Moq;

namespace CleanArchCqrs.Tests.Users;

public sealed class UpdateMeCommandHandlerTests
{
    private static User SeedUser(CleanArchCqrs.Infrastructure.Persistence.AppDbContext db,
        Guid? tenantId = null, Guid? departmentId = null)
    {
        var tid = tenantId ?? Guid.NewGuid();
        var user = new User(tid, departmentId, "user@test.com", "First", "Last", "+84900000000")
        {
            IsActive = true,
        };
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    private static (UpdateMeCommandHandler handler, Mock<ICurrentUserService> currentUserMock)
        BuildHandler(CleanArchCqrs.Infrastructure.Persistence.AppDbContext db, Guid userId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(s => s.UserId).Returns(userId);
        mock.Setup(s => s.IsAuthenticated).Returns(true);
        return (new UpdateMeCommandHandler(db, mock.Object), mock);
    }

    [Fact]
    public async Task UpdateMe_PersistsSixFields_AndIgnoresIdentityColumns()
    {
        var db = TestDbContextFactory.Create();
        var user = SeedUser(db);
        var originalEmail = user.Email;
        var originalTenantId = user.TenantId;
        var originalDeptId = user.DepartmentId;
        var originalAuthVer = user.AuthorizationVersion;
        var (handler, _) = BuildHandler(db, user.Id);

        var cmd = new UpdateMeCommand("NewFirst", "NewLast", "+84911111111",
            "Engineer", "Hanoi", "Asia/Ho_Chi_Minh");

        var result = await handler.Handle(cmd, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var saved = db.Users.Single(u => u.Id == user.Id);
        Assert.Equal("NewFirst", saved.FirstName);
        Assert.Equal("NewLast", saved.LastName);
        Assert.Equal("+84911111111", saved.PhoneNumber);
        Assert.Equal("Engineer", saved.JobTitle);
        Assert.Equal("Hanoi", saved.Location);
        Assert.Equal("Asia/Ho_Chi_Minh", saved.Timezone);
        // Identity columns must not change
        Assert.Equal(originalEmail, saved.Email);
        Assert.Equal(true, saved.IsActive);
        Assert.Equal(originalTenantId, saved.TenantId);
        Assert.Equal(originalDeptId, saved.DepartmentId);
    }

    [Fact]
    public async Task UpdateMe_DoesNotBumpAuthorizationVersion()
    {
        var db = TestDbContextFactory.Create();
        var user = SeedUser(db);
        var versionBefore = user.AuthorizationVersion;
        var (handler, _) = BuildHandler(db, user.Id);

        await handler.Handle(
            new UpdateMeCommand("A", "B", null, null, null, null),
            CancellationToken.None);

        var saved = db.Users.Single(u => u.Id == user.Id);
        Assert.Equal(versionBefore, saved.AuthorizationVersion);
    }

    [Fact]
    public async Task UpdateMe_TakesUserIdFromCurrentUserService_NotFromRequest()
    {
        var db = TestDbContextFactory.Create();
        var userA = SeedUser(db);
        var userB = SeedUser(db);

        // ICurrentUserService returns userA
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(s => s.UserId).Returns(userA.Id);
        var handler = new UpdateMeCommandHandler(db, mock.Object);

        await handler.Handle(
            new UpdateMeCommand("Changed", "Name", null, null, null, null),
            CancellationToken.None);

        var a = db.Users.Single(u => u.Id == userA.Id);
        var b = db.Users.Single(u => u.Id == userB.Id);
        Assert.Equal("Changed", a.FirstName);
        Assert.Equal("First", b.FirstName); // B unchanged
    }

    [Theory]
    [InlineData("Asia/Not_A_Zone")]
    [InlineData("")]
    public async Task UpdateMe_RejectsInvalidTimezone(string tz)
    {
        var validator = new UpdateMeCommandValidator();
        var cmd = new UpdateMeCommand("A", "B", null, null, null, tz);
        var result = await validator.ValidateAsync(cmd);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMeCommand.Timezone));
    }

    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyz")]
    [InlineData("call me tomorrow")]
    public async Task UpdateMe_RejectsInvalidPhone(string phone)
    {
        var result = await new UpdateMeCommandValidator().ValidateAsync(new UpdateMeCommand("A", "B", phone, null, null, null));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMeCommand.PhoneNumber));
    }

    [Fact]
    public async Task UpdateMe_NormalizesOptionalFieldsAndRecordsAuditWithoutContactValues()
    {
        await using var db = TestDbContextFactory.Create();
        var user = SeedUser(db); var (handler, _) = BuildHandler(db, user.Id);
        await handler.Handle(new("  First  ", " Last ", " +84 123 ", "   ", " Hanoi ", null), default);
        Assert.Equal("First", user.FirstName); Assert.Equal("Last", user.LastName);
        Assert.Equal("+84 123", user.PhoneNumber); Assert.Null(user.JobTitle); Assert.Equal("Hanoi", user.Location);
        var audit = Assert.Single(db.AuditLogs); Assert.Equal("UpdateOwnProfile", audit.Action);
        Assert.DoesNotContain("+84", audit.Details!);
    }

    [Fact]
    public async Task UpdateMe_BlankPhoneNumber_StoredAsNull()
    {
        var db = TestDbContextFactory.Create();
        var user = SeedUser(db);
        var (handler, _) = BuildHandler(db, user.Id);

        await handler.Handle(
            new UpdateMeCommand("A", "B", "   ", null, null, null),
            CancellationToken.None);

        var saved = db.Users.Single(u => u.Id == user.Id);
        Assert.Null(saved.PhoneNumber);
    }
}
