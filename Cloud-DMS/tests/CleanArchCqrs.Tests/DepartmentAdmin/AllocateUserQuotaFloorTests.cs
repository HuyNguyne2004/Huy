using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// AllocateUserStorageQuotaCommandHandler trả message gốc từ BusinessRuleException khi quota vi phạm sàn,
/// thay vì bọc thành "Đã xảy ra lỗi trong quá trình điều phối...".
/// </summary>
public sealed class AllocateUserQuotaFloorTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public async Task AllocateUser_BelowFloor_ReturnsFailureWithFloorMessage()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId   = Guid.NewGuid();
        var userId   = Guid.NewGuid();
        var provId   = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
            { Id = provId, Name = "G", TotalCapacityBytes = 20 * GB, IsActive = true, ConfigEncrypted = string.Empty });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "u@test.example", "A", "B", null) { Id = userId });
        db.SaveChanges();

        var svc = new QuotaAllocationService(db);
        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 10 * GB, provId, default);
        await db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.Department, deptId, 10 * GB, null, default);
        await db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, userId, 5 * GB, null, default);
        await db.SaveChangesAsync();

        // User đang dùng 4GiB — sàn = 4GiB
        var leaf = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == userId);
        leaf.UsedBytes = 4 * GB;
        await db.SaveChangesAsync();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.Role).Returns("SystemAdmin");
        currentUser.Setup(x => x.TenantId).Returns(tenantId);

        var handler = new AllocateUserStorageQuotaCommandHandler(
            db, currentUser.Object, svc,
            NullLogger<AllocateUserStorageQuotaCommandHandler>.Instance);

        // Yêu cầu đặt quota về 2GiB < sàn 4GiB
        var result = await handler.Handle(
            new AllocateUserStorageQuotaCommand(deptId, userId, 2 * GB),
            default);

        Assert.False(result.IsSuccess);
        var floor = QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.User, 4 * GB);
        Assert.Equal(floor, result.Errors.Single());
    }
}
