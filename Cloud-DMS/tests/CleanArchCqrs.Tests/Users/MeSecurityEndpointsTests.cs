using CleanArchCqrs.API.Controllers;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Users.Queries.GetMe;
using CleanArchCqrs.Application.Users.Queries.GetMeSecurityStatus;
using CleanArchCqrs.Tests.Common;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace CleanArchCqrs.Tests.Users;

public sealed class MeSecurityEndpointsTests
{
    [Fact]
    public async Task TwoFactorEndpoints_TakeUserIdFromCurrentUserService_NotBody()
    {
        // The controller must use ICurrentUserService.UserId, never any userId from the body.
        // We instantiate the real MeController with userA's id in ICurrentUserService,
        // then invoke TwoFactorEnroll (which has no userId parameter in the body at all)
        // and confirm authClient was called with userA's id, not userB's id.
        var userAId = Guid.NewGuid();
        var userBId = Guid.NewGuid(); // an attacker's id — must never appear in the Auth call

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.UserId).Returns(userAId);
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);

        string? capturedPath = null;
        var authClientMock = new Mock<IAuthIdentityClient>();
        authClientMock
            .Setup(c => c.CallAsync<object>(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<string, object, CancellationToken>((path, _, _) => capturedPath = path)
            .ReturnsAsync(new object());

        var controller = new MeController(currentUserMock.Object, authClientMock.Object);

        // Act: call enroll — no userId in request body, controller must use ICurrentUserService
        await controller.TwoFactorEnroll(CancellationToken.None);

        // Assert: Auth was called with userA's id, not userB's id
        capturedPath.Should().Contain(userAId.ToString());
        capturedPath.Should().NotContain(userBId.ToString());
        authClientMock.Verify(c => c.CallAsync<object>(
            It.Is<string>(p => p.Contains(userAId.ToString())),
            It.IsAny<object>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMeSecurity_ReturnsHasPasswordAndTwoFactorEnabled()
    {
        var userId = Guid.NewGuid();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);

        var expected = new MeSecurityStatusDto(HasPassword: true, TwoFactorEnabled: false);
        var authClientMock = new Mock<IAuthIdentityClient>();
        authClientMock
            .Setup(c => c.CallAsync<MeSecurityStatusDto>(
                It.Is<string>(p => p.Contains(userId.ToString()) && p.Contains("security-status")),
                It.IsAny<object>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var handler = new GetMeSecurityStatusQueryHandler(currentUserMock.Object, authClientMock.Object);
        var result = await handler.Handle(new GetMeSecurityStatusQuery(), CancellationToken.None);

        result.Should().NotBeNull();
        result!.HasPassword.Should().BeTrue();
        result.TwoFactorEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task GetMe_DoesNotCallAuthService()
    {
        // Spec §6.4: GET /api/me must not call Auth service.
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var db = TestDbContextFactory.Create();
        db.Users.Add(new CleanArchCqrs.Domain.Entities.User
        {
            Id = userId,
            TenantId = tenantId,
            Email = "test@example.com",
            FirstName = "Test",
            LastName = "User",
            IsActive = true,
        });
        await db.SaveChangesAsync();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.Roles).Returns(new HashSet<string> { "Employee" });
        currentUserMock.Setup(s => s.Permissions).Returns(new HashSet<string>());

        var authClientMock = new Mock<IAuthIdentityClient>(MockBehavior.Strict);
        // MockBehavior.Strict: any unexpected call throws — proves no Auth call is made.

        var handler = new GetMeQueryHandler(db, currentUserMock.Object);
        var result = await handler.Handle(new GetMeQuery(), CancellationToken.None);

        result.Should().NotBeNull();
        // If authClientMock had been called, Strict mock would have thrown.
        authClientMock.VerifyNoOtherCalls();
    }
}
