using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReplacePendingTenantAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class ReplacePendingTenantAdminCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IInvitationIssuer> _invitationIssuerMock = new();

    public ReplacePendingTenantAdminCommandHandlerTests()
    {
        _currentUserServiceMock.Setup(u => u.Role).Returns("SystemAdmin");
        _currentUserServiceMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _invitationIssuerMock.Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("mock_token_replace_admin_456");
    }

    private static (Tenant tenant, User pendingAdmin, Role adminRole) SeedTenantWithPendingAdmin(AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "TechCorp", "TC", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var adminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên Doanh nghiệp");
        context.Roles.Add(adminRole);

        var pendingAdmin = new User(tenant.Id, null, "wrong.email@techcorp.com", "John", "Doe", null)
        {
            EmailConfirmed = false,
            IsActive = true
        };
        context.Users.Add(pendingAdmin);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), pendingAdmin.Id, adminRole.Id) { Role = adminRole });

        context.SaveChanges();
        return (tenant, pendingAdmin, adminRole);
    }

    [Fact]
    public async Task Handle_CallerNotSystemAdmin_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        _currentUserServiceMock.Setup(u => u.Role).Returns("TenantAdmin");

        var handler = new ReplacePendingTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingTenantAdminCommandHandler>.Instance);

        var result = await handler.Handle(
            new ReplacePendingTenantAdminCommand(Guid.NewGuid(), "new.email@test.com", "An", "Nguyen", null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("SystemAdmin");
    }

    [Fact]
    public async Task Handle_TenantNotFound_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();

        var handler = new ReplacePendingTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingTenantAdminCommandHandler>.Instance);

        var result = await handler.Handle(
            new ReplacePendingTenantAdminCommand(Guid.NewGuid(), "new.email@test.com", "An", "Nguyen", null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không tìm thấy tổ chức");
    }

    [Fact]
    public async Task Handle_NoPendingTenantAdmin_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, pendingAdmin, _) = SeedTenantWithPendingAdmin(context);
        pendingAdmin.EmailConfirmed = true; // Đã kích hoạt
        await context.SaveChangesAsync();

        var handler = new ReplacePendingTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingTenantAdminCommandHandler>.Instance);

        var result = await handler.Handle(
            new ReplacePendingTenantAdminCommand(tenant.Id, "correct.email@techcorp.com", "An", "Nguyen", null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đang hoạt động bình thường");
    }

    [Fact]
    public async Task Handle_Success_ReplacesPendingAdmin_CreatesNewUser_AndIssuesInvitation()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, pendingAdmin, adminRole) = SeedTenantWithPendingAdmin(context);

        var handler = new ReplacePendingTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingTenantAdminCommandHandler>.Instance);

        var command = new ReplacePendingTenantAdminCommand(
            TenantId: tenant.Id,
            Email: "correct.admin@techcorp.com",
            FirstName: "An",
            LastName: "Nguyen",
            PhoneNumber: "0987654321",
            Note: "Sửa lại email nhập sai");

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.NewAdminEmail.Should().Be("correct.admin@techcorp.com");
        result.Value.Status.Should().Be("InvitationSent");

        // Kiểm tra user cũ bị xóa/gỡ
        var oldUser = await context.Users.FindAsync(pendingAdmin.Id);
        oldUser.Should().BeNull("user nhập sai email chưa từng đăng nhập phải bị dọn dẹp");

        // Kiểm tra user mới được tạo
        var newUser = await context.Users
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Email == "correct.admin@techcorp.com");
        newUser.Should().NotBeNull();
        newUser!.TenantId.Should().Be(tenant.Id);
        newUser.EmailConfirmed.Should().BeFalse();
        newUser.UserRoles.Should().Contain(ur => ur.RoleId == adminRole.Id);

        // Kiểm tra token được phát hành
        _invitationIssuerMock.Verify(i => i.IssueAsync(
            It.Is<User>(u => u.Id == newUser.Id),
            "TenantAdminInvitation",
            It.IsAny<TimeSpan>(),
            It.IsAny<CancellationToken>()), Times.Once);

        // Kiểm tra email được gửi
        _emailServiceMock.Verify(e => e.SendTenantAdminInvitationAsync(
            "correct.admin@techcorp.com",
            "An Nguyen",
            tenant.Name,
            "mock_token_replace_admin_456",
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
