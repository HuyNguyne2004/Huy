using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CloudDms.IntegrationTests.Drive;

/// <summary>
/// @ears EARS-26 (offboard-employee v2.0.0): xác nhận trên MySQL thật rằng thư mục bàn giao
/// tại Kho chung (DepartmentShared) bị từ chối xác nhận tiếp nhận và KHÔNG thay đổi dữ liệu.
/// </summary>
[Collection("Multipart recovery quota MySQL")]
public sealed class ConfirmHandoverReceiptIntegrationTests(MySqlFixture mysql)
{
    [Fact]
    public async Task DepartmentSharedHandover_ConfirmRejected_RealDb_NoSideEffects()
    {
        // Arrange — seed vào MySQL thật
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var handoverId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var recipientId = Guid.NewGuid();
        var grantId = Guid.NewGuid();

        await using (var seed = mysql.CreateDbContext())
        {
            seed.Tenants.Add(new Tenant(tenantId, "Handover", Guid.NewGuid().ToString("N")[..8], 10000));
            seed.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
            seed.Folders.AddRange(
                new Folder
                {
                    Id = handoverId, TenantId = tenantId, Name = "[Bàn giao] Dev A",
                    DriveKind = DriveKind.DepartmentShared, DriveOwnerId = deptId, DepartmentId = deptId,
                    IsPendingHandover = true, ParentFolderId = null
                },
                new Folder
                {
                    Id = childId, TenantId = tenantId, Name = "Dự án X",
                    DriveKind = DriveKind.DepartmentShared, DriveOwnerId = deptId, DepartmentId = deptId,
                    IsPendingHandover = false, ParentFolderId = handoverId
                });
            seed.ResourceGrants.Add(new ResourceGrant
            {
                Id = grantId, TenantId = tenantId,
                ResourceKind = ResourceKind.Folder, ResourceId = handoverId,
                PrincipalKind = PrincipalKind.User, PrincipalId = recipientId,
                Role = ResourceRole.Viewer, ExpiresAt = null
            });
            await seed.SaveChangesAsync();
        }

        // Act — gọi handler thật trên DbContext thật
        await using var db = mysql.CreateDbContext();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(s => s.IsAuthenticated).Returns(true);
        currentUser.Setup(s => s.UserId).Returns(Guid.NewGuid());

        var handler = new ConfirmHandoverReceiptCommandHandler(
            db,
            Mock.Of<IDriveAccessService>(),
            currentUser.Object);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverId), default);

        // Assert — bị từ chối đúng thông báo EARS-26
        Assert.False(result.IsSuccess);
        Assert.Contains(HandoverMessages.SharedNoConfirm, result.Error);

        // Không side effect trên DB thật (đọc lại bằng context mới)
        await using var verify = mysql.CreateDbContext();
        var folder = await verify.Folders.FirstOrDefaultAsync(f => f.Id == handoverId);
        Assert.NotNull(folder);
        Assert.True(folder!.IsPendingHandover);

        var child = await verify.Folders.FirstOrDefaultAsync(f => f.Id == childId);
        Assert.NotNull(child);
        Assert.Equal(handoverId, child!.ParentFolderId);

        Assert.Equal(1, await verify.ResourceGrants.CountAsync(g => g.ResourceId == handoverId));
    }
}
