using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.UserLifecycle;

/// <summary>
/// Kiểm thử bảo mật cho Phương án A: Bản chụp Chỉ đọc (Read-Only Snapshot - EARS-24)
/// Xác thực người tiếp nhận không thể ghi/tải lên trực tiếp vào Kho chung phòng ban, nhưng có thể đọc và sao chép.
/// </summary>
public class OffboardEmployeeSecurityTests
{
    private static readonly AccessPolicyEvaluator Evaluator = new();

    private static UserAccessSnapshot MakeUserSnapshot(Guid userId, Guid tenantId, Guid? departmentId, string role, string[] permissions)
    {
        var roleSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role };
        var permSet = new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase);
        return new UserAccessSnapshot(userId, tenantId, departmentId, true, 1, roleSet, permSet);
    }

    private static ResourceAccessSnapshot MakeResourceSnapshot(Guid id, Guid tenantId, Guid ownerId, DriveKind driveKind, Guid driveOwnerId)
        => new(id, tenantId, null, ownerId, FileLifecycle.Active, 1, driveKind, driveOwnerId);

    private static SessionAccessSnapshot ActiveSession(Guid userId) =>
        new(Guid.NewGuid(), userId, true, DateTimeOffset.UtcNow.AddHours(1), 1, true);

    private static AccessEvaluationInput BuildInput(
        UserAccessSnapshot user,
        SessionAccessSnapshot session,
        ResourceAccessSnapshot? resource,
        IReadOnlyList<ShareGrant>? grants = null)
        => new AccessEvaluationInput(
            user,
            session,
            resource,
            grants ?? Array.Empty<ShareGrant>(),
            new[] { new ScopeAccessSnapshot("s", 1, false, true) },
            true,
            DateTimeOffset.UtcNow,
            "gen1",
            new AuthorizationTarget("file", resource?.Id))
        {
            Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1)
        };

    [Fact]
    public async Task Employee_CannotUploadOrManage_DepartmentSharedHandoverFolder_ThrowsDriveAccessDeniedException()
    {
        // Arrange (EARS-24: Nhân viên thường cố tình tải file hoặc thao tác quản lý trên Kho chung phòng ban)
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH");
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);

        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(employeeRole);

        var employee = new User(tenant.Id, dept.Id, "dev@acme.com", "Văn B", "Trần", "0901111111");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
            Name = "[Bàn giao] Nguyen Van A - 2026-10-30",
            ParentFolderId = null
        };
        context.Folders.Add(handoverFolder);
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserServiceMock.Setup(s => s.UserId).Returns(employee.Id);

        var driveAccessService = new DriveAccessService(currentUserServiceMock.Object, context);

        // Act & Assert
        // Khi UploadFileCommandHandler nhận FolderId, nó gọi driveAccess.EnsureCanManageAsync(targetFolder.DriveKind, targetFolder.DriveOwnerId)
        var act = async () => await driveAccessService.EnsureCanManageAsync(
            handoverFolder.DriveKind,
            handoverFolder.DriveOwnerId,
            CancellationToken.None);

        await act.Should().ThrowAsync<DriveAccessDeniedException>()
            .WithMessage("Bạn không có quyền truy cập Drive này.");
    }

    [Fact]
    public void Employee_WithReadShareGrant_CanRead_ButCannotWriteOrDelete()
    {
        // Arrange (Phương án A: Người tiếp nhận chỉ được cấp quyền CanRead trên file bàn giao)
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var formerEmployee = Guid.NewGuid();
        var targetColleague = Guid.NewGuid();

        var userSnapshot = MakeUserSnapshot(
            targetColleague,
            tenantId,
            deptId,
            "Employee",
            new[] { PermissionNames.FileRead, PermissionNames.FileUpdate, PermissionNames.FileDelete });

        var session = ActiveSession(targetColleague);

        // Resource trong Kho chung phòng ban
        var fileResource = MakeResourceSnapshot(
            Guid.NewGuid(),
            tenantId,
            formerEmployee,
            DriveKind.DepartmentShared,
            deptId);

        // FileShare grant chỉ có CanRead = true, CanWrite = false, CanDelete = false
        var readOnlyGrant = new ShareGrant(
            UserId: targetColleague,
            CanRead: true,
            CanWrite: false,
            CanDelete: false,
            ExpiresAt: null);

        var input = BuildInput(userSnapshot, session, fileResource, new[] { readOnlyGrant });

        // Act & Assert:
        // 1. Được phép ĐỌC & TẢI VỀ (FileRead -> Allow)
        var readResult = Evaluator.Evaluate(input, PermissionNames.FileRead);
        readResult.Decision.Should().Be(AuthorizationDecision.Allow);

        // 2. BỊ TỪ CHỐI GHI / CẬP NHẬT TRỰC TIẾP (FileUpdate -> Deny)
        var writeResult = Evaluator.Evaluate(input, PermissionNames.FileUpdate);
        writeResult.Decision.Should().Be(AuthorizationDecision.Deny);

        // 3. BỊ TỪ CHỐI XÓA (FileDelete -> Deny)
        var deleteResult = Evaluator.Evaluate(input, PermissionNames.FileDelete);
        deleteResult.Decision.Should().Be(AuthorizationDecision.Deny);
    }

    [Fact]
    public async Task OtherEmployee_WithoutGrant_CannotSeePendingHandoverFolder_InDepartmentShared()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH");
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);

        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(employeeRole);

        var otherEmployee = new User(tenant.Id, dept.Id, "other@acme.com", "Văn C", "Nguyễn", "0901111111");
        context.Users.Add(otherEmployee);
        context.UserRoles.Add(new UserRole { UserId = otherEmployee.Id, RoleId = employeeRole.Id });

        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
            Name = "[Bàn giao] Leaver - 2026-11-27",
            IsPendingHandover = true,
            ParentFolderId = null
        };
        var publicFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
            Name = "TaiLieuChung",
            IsPendingHandover = false,
            ParentFolderId = null
        };
        context.Folders.AddRange(handoverFolder, publicFolder);
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserServiceMock.Setup(s => s.UserId).Returns(otherEmployee.Id);

        var reader = new DriveChildrenReader(context, currentUserServiceMock.Object);
        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);

        // Act
        var result = await reader.ReadAsync(driveRef, null, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Folders.Should().ContainSingle(f => f.Name == "TaiLieuChung");
        result.Value.Folders.Should().NotContain(f => f.Name == handoverFolder.Name);

        // Cố tình gõ trực tiếp folderId bàn giao: Bị từ chối
        var directAccessResult = await reader.ReadAsync(driveRef, handoverFolder.Id, CancellationToken.None);
        directAccessResult.IsSuccess.Should().BeFalse();
        directAccessResult.Error.Should().Contain("Bạn không có quyền truy cập");
    }

    [Fact]
    public async Task TargetEmployee_WithGrant_CanSeePendingHandoverFolder_InDepartmentShared()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH");
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);

        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(employeeRole);

        var targetEmployee = new User(tenant.Id, dept.Id, "target@acme.com", "Văn B", "Trần", "0902222222");
        context.Users.Add(targetEmployee);
        context.UserRoles.Add(new UserRole { UserId = targetEmployee.Id, RoleId = employeeRole.Id });

        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
            Name = "[Bàn giao] Leaver - 2026-11-27",
            IsPendingHandover = true,
            ParentFolderId = null
        };
        context.Folders.Add(handoverFolder);

        // Cấp ResourceGrant cho targetEmployee
        context.ResourceGrants.Add(new ResourceGrant
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            ResourceKind = ResourceKind.Folder,
            ResourceId = handoverFolder.Id,
            PrincipalKind = PrincipalKind.User,
            PrincipalId = targetEmployee.Id,
            Role = ResourceRole.Viewer,
            ExpiresAt = null
        });
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserServiceMock.Setup(s => s.UserId).Returns(targetEmployee.Id);

        var reader = new DriveChildrenReader(context, currentUserServiceMock.Object);
        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);

        // Act
        var result = await reader.ReadAsync(driveRef, null, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Folders.Should().ContainSingle(f => f.Name == handoverFolder.Name);

        // Mở trực tiếp thư mục bàn giao thành công
        var directAccessResult = await reader.ReadAsync(driveRef, handoverFolder.Id, CancellationToken.None);
        directAccessResult.IsSuccess.Should().BeTrue();
    }
}

