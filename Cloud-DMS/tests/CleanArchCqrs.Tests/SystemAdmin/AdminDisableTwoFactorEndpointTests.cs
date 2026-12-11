using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.AdminDisable2Fa;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class AdminDisableTwoFactorEndpointTests
{
    private readonly Mock<ICurrentUserService> _currentUser = new();
    private readonly Mock<IAuthIdentityClient> _authClient = new();

    public AdminDisableTwoFactorEndpointTests()
    {
        _currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());
    }

    private AdminDisable2FaCommandHandler CreateHandler(CleanArchCqrs.Infrastructure.Persistence.AppDbContext db)
        => new(db, _currentUser.Object, _authClient.Object);

    [Fact]
    public async Task AdminDisableEndpoint_RequiresSystemManagePolicy()
    {
        // The endpoint [Authorize(Policy = "system.manage")] is enforced at the controller level.
        // Architecture test EndpointAuthorizationCoverageTests.EveryActionIsProtectedOrAllowlisted
        // already covers this. Here we verify via reflection as a belt-and-suspenders check.
        var controllerType = typeof(CleanArchCqrs.API.Controllers.Admin.UsersController);
        var method = controllerType.GetMethod("AdminDisable2Fa");
        Assert.NotNull(method);

        var authorize = method!.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Concat(controllerType.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: true)
                .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>())
            .ToList();

        Assert.Contains(authorize, a => a.Policy == "system.manage");
    }

    [Fact]
    public async Task Handle_CallsAuthService_AndWritesAuditLog()
    {
        using var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, Email = $"{userId:N}@test.com", FirstName = "A", LastName = "B" });
        await db.SaveChangesAsync();

        _authClient
            .Setup(c => c.CallAsync<object>($"{userId}/2fa/admin-disable", It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new object());

        var result = await CreateHandler(db).Handle(new AdminDisable2FaCommand(userId), default);

        Assert.True(result.IsSuccess);
        _authClient.Verify(c => c.CallAsync<object>($"{userId}/2fa/admin-disable", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        var log = await db.AuditLogs.SingleOrDefaultAsync(l => l.EntityId == userId && l.Action == "ADMIN_DISABLE_2FA");
        Assert.NotNull(log);
    }

    [Fact]
    public async Task Handle_UserNotFound_ReturnsFailure()
    {
        using var db = TestDbContextFactory.Create();
        var result = await CreateHandler(db).Handle(new AdminDisable2FaCommand(Guid.NewGuid()), default);
        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task Handle_AuthServiceThrows_PropagatesException()
    {
        using var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, Email = $"{userId:N}@test.com", FirstName = "A", LastName = "B" });
        await db.SaveChangesAsync();

        _authClient
            .Setup(c => c.CallAsync<object>(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SecurityUnavailableException());

        await Assert.ThrowsAsync<SecurityUnavailableException>(
            () => CreateHandler(db).Handle(new AdminDisable2FaCommand(userId), default));
    }
}
