using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.ReplacePendingDepartmentLead;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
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

namespace CleanArchCqrs.Tests.TenantAdmin;

public class ReplacePendingDepartmentLeadCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IQuotaAllocationService> _quotaAllocationServiceMock = new();
    private readonly Mock<IHandoverPhysicalRelocator> _physicalRelocatorMock = new();
    private readonly Mock<IAccountFolderProvisioningService> _folderProvisioningMock = new();
    private readonly Mock<IInvitationIssuer> _invitationIssuerMock = new();
    private readonly Mock<IAuthIdentityClient> _authIdentityClientMock = new();

    public ReplacePendingDepartmentLeadCommandHandlerTests()
    {
        _invitationIssuerMock.Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("mock_token_replace_lead_123");
        _authIdentityClientMock.Setup(a => a.IsActivatedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
    }

    private static (Tenant tenant, Department dept, User pendingLead, Role deptAdminRole, Role empRole) SeedContext(AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Kỹ thuật", "TECH");
        context.Departments.Add(dept);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var empRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.AddRange(deptAdminRole, empRole);

        var pendingLead = new User(tenant.Id, dept.Id, "pending.lead@acme.com", "David", "Lead", null)
        {
            EmailConfirmed = false,
            IsActive = true
        };
        context.Users.Add(pendingLead);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), pendingLead.Id, deptAdminRole.Id) { Role = deptAdminRole });

        context.SaveChanges();
        return (tenant, dept, pendingLead, deptAdminRole, empRole);
    }

    [Fact]
    public async Task Handle_CallerFromDifferentTenant_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, _, _) = SeedContext(context);

        _currentUserServiceMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(u => u.TenantId).Returns(Guid.NewGuid()); // Different tenant

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance);

        var result = await handler.Handle(
            new ReplacePendingDepartmentLeadCommand(
                TenantId: tenant.Id,
                DepartmentId: dept.Id,
                NewAdminEmail: "new@test.com",
                NewAdminFirstName: "New",
                NewAdminLastName: "Lead"),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Bạn không có quyền thực hiện thao tác trên tổ chức khác.");
    }

    [Fact]
    public async Task Handle_DepartmentNotFound_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, _, _, _, _) = SeedContext(context);

        _currentUserServiceMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(u => u.TenantId).Returns(tenant.Id);

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance);

        var result = await handler.Handle(
            new ReplacePendingDepartmentLeadCommand(
                TenantId: tenant.Id,
                DepartmentId: Guid.NewGuid(),
                NewAdminEmail: "new@test.com",
                NewAdminFirstName: "New",
                NewAdminLastName: "Lead"),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không tìm thấy phòng ban");
    }

    [Fact]
    public async Task Handle_NoPendingLeadInDepartment_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, pendingLead, _, _) = SeedContext(context);

        // Mark lead as already activated
        pendingLead.EmailConfirmed = true;
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(u => u.TenantId).Returns(tenant.Id);

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance);

        var result = await handler.Handle(
            new ReplacePendingDepartmentLeadCommand(
                TenantId: tenant.Id,
                DepartmentId: dept.Id,
                NewAdminEmail: "new@test.com",
                NewAdminFirstName: "New",
                NewAdminLastName: "Lead"),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không tìm thấy Trưởng phòng nào đang chờ kích hoạt");
    }

    [Fact]
    public async Task Handle_PendingLeadAlreadyActivatedInAuth_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, _, _) = SeedContext(context);

        _currentUserServiceMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(u => u.TenantId).Returns(tenant.Id);

        // Auth báo đã kích hoạt
        _authIdentityClientMock.Setup(a => a.IsActivatedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance,
            authIdentityClient: _authIdentityClientMock.Object);

        var result = await handler.Handle(
            new ReplacePendingDepartmentLeadCommand(
                TenantId: tenant.Id,
                DepartmentId: dept.Id,
                NewAdminEmail: "new@test.com",
                NewAdminFirstName: "New",
                NewAdminLastName: "Lead"),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đã kích hoạt");
    }

    [Fact]
    public async Task Handle_Success_InviteNewExternalLead_TransfersDriveOwnerAndCleansOldPendingLead()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, pendingLead, _, _) = SeedContext(context);

        var originalFormerLeadId = Guid.NewGuid();

        // Tạo folder bàn giao có OwnerId là trưởng phòng cũ, DriveOwnerId là pendingLead
        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "[Bàn giao] Ho so du an",
            OwnerId = originalFormerLeadId,
            DriveOwnerId = pendingLead.Id,
            DriveKind = DriveKind.Personal
        };
        context.Folders.Add(handoverFolder);

        var handoverFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            FolderId = handoverFolder.Id,
            Name = "Ke_hoach.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1024,
            OwnerId = originalFormerLeadId,
            DriveOwnerId = pendingLead.Id,
            DriveKind = DriveKind.Personal
        };
        context.FileEntries.Add(handoverFile);
        await context.SaveChangesAsync();

        _currentUserMockSetup(tenant.Id);

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance,
            authIdentityClient: _authIdentityClientMock.Object);

        var command = new ReplacePendingDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            NewAdminEmail: "replaced.lead@acme.com",
            NewAdminFirstName: "Robert",
            NewAdminLastName: "Taylor",
            Note: "Email sửa lại chính xác");

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.SuccessionType.Should().Be("ExternalInvitation");
        result.Value.NewLeadEmail.Should().Be("replaced.lead@acme.com");

        // Kiểm tra user mới được tạo
        var newUser = await context.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Email == "replaced.lead@acme.com");

        newUser.Should().NotBeNull();
        newUser!.DepartmentId.Should().Be(dept.Id);
        newUser.UserRoles.Should().Contain(ur => ur.Role.Name == "DepartmentAdmin");

        // Kiểm tra DriveOwnerId đã chuyển sang user mới nhưng OwnerId cũ được bảo toàn
        var updatedFolder = await context.Folders.FirstAsync(f => f.Id == handoverFolder.Id);
        updatedFolder.DriveOwnerId.Should().Be(newUser.Id);
        updatedFolder.OwnerId.Should().Be(originalFormerLeadId, "OwnerId gốc của TP cũ phải được bảo toàn");

        var updatedFile = await context.FileEntries.FirstAsync(f => f.Id == handoverFile.Id);
        updatedFile.DriveOwnerId.Should().Be(newUser.Id);
        updatedFile.OwnerId.Should().Be(originalFormerLeadId, "OwnerId gốc của file phải được bảo toàn");

        // Kiểm tra user pending cũ đã bị dọn dẹp khỏi bảng Users
        var oldUserExists = await context.Users.AnyAsync(u => u.Id == pendingLead.Id);
        oldUserExists.Should().BeFalse("User chờ kích hoạt bị gõ nhầm email phải được dọn dẹp sạch sẽ");
    }

    [Fact]
    public async Task Handle_Success_PromoteInternalEmployee_TransfersDriveOwnerAndCleansOldPendingLead()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, pendingLead, deptAdminRole, empRole) = SeedContext(context);

        var originalFormerLeadId = Guid.NewGuid();

        // Tạo nhân viên nội bộ sẵn có trong phòng ban
        var internalEmp = new User(tenant.Id, dept.Id, "internal.emp@acme.com", "Alice", "Smith", null)
        {
            EmailConfirmed = true,
            IsActive = true
        };
        context.Users.Add(internalEmp);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), internalEmp.Id, empRole.Id) { Role = empRole });

        // Tạo folder bàn giao
        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "[Bàn giao] Du lieu noi bo",
            OwnerId = originalFormerLeadId,
            DriveOwnerId = pendingLead.Id,
            DriveKind = DriveKind.Personal
        };
        context.Folders.Add(handoverFolder);
        await context.SaveChangesAsync();

        _currentUserMockSetup(tenant.Id);

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance,
            authIdentityClient: _authIdentityClientMock.Object);

        var command = new ReplacePendingDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: internalEmp.Id,
            Note: "Chỉ định nhân viên nội bộ thay thế");

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.SuccessionType.Should().Be("InternalEmployee");
        result.Value.NewLeadId.Should().Be(internalEmp.Id);

        // Kiểm tra nhân viên nội bộ đã được nâng quyền DepartmentAdmin
        var updatedInternalEmp = await context.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstAsync(u => u.Id == internalEmp.Id);

        updatedInternalEmp.UserRoles.Should().Contain(ur => ur.Role.Name == "DepartmentAdmin");

        // Kiểm tra DriveOwnerId đã chuyển sang internalEmp
        var updatedFolder = await context.Folders.FirstAsync(f => f.Id == handoverFolder.Id);
        updatedFolder.DriveOwnerId.Should().Be(internalEmp.Id);
        updatedFolder.OwnerId.Should().Be(originalFormerLeadId);

        // User pending cũ đã bị dọn dẹp
        var oldUserExists = await context.Users.AnyAsync(u => u.Id == pendingLead.Id);
        oldUserExists.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_WhenPendingLeadHasRetainedQuotaHistory_UnlinksAndDeactivatesInsteadOfHardDelete()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, pendingLead, _, empRole) = SeedContext(context);

        var internalEmp = new User(tenant.Id, dept.Id, "internal.emp@acme.com", "Alice", "Smith", null)
        {
            EmailConfirmed = true,
            IsActive = true
        };
        context.Users.Add(internalEmp);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), internalEmp.Id, empRole.Id) { Role = empRole });

        // Tạo QuotaHistory (FK RESTRICT trong MySQL) cho pendingLead khi nhận hạn mức 10GB
        context.QuotaHistories.Add(new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = pendingLead.Id,
            EventType = QuotaHistoryEventType.InitialGrant,
            OldQuotaBytes = 0,
            NewQuotaBytes = 10L * 1024 * 1024 * 1024,
            OccurredAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        _currentUserMockSetup(tenant.Id);

        var handler = new ReplacePendingDepartmentLeadCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _invitationIssuerMock.Object,
            NullLogger<ReplacePendingDepartmentLeadCommandHandler>.Instance,
            authIdentityClient: _authIdentityClientMock.Object);

        var command = new ReplacePendingDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: internalEmp.Id,
            Note: "Thay thế pending lead đã có lịch sử quota");

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        // Không hard-delete để tránh MySQL FK 1451, mà gỡ liên kết và vô hiệu hóa
        var preservedOldLead = await context.Users
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Id == pendingLead.Id);
        preservedOldLead.Should().NotBeNull();
        preservedOldLead!.IsActive.Should().BeFalse();
        preservedOldLead.TenantId.Should().BeNull();
        preservedOldLead.DepartmentId.Should().BeNull();
        preservedOldLead.UserRoles.Should().BeEmpty();
    }

    private void _currentUserMockSetup(Guid tenantId)
    {
        _currentUserServiceMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(u => u.TenantId).Returns(tenantId);
        _currentUserServiceMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
    }
}
