using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartments;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

public class AllocateDepartmentStorageQuotaCommandHandlerTests
{
    private const long GB = 1024L * 1024 * 1024;
    private static readonly DateTime Drive1CreatedAt = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Drive2CreatedAt = new(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    private sealed record SeedData(
        AppDbContext Db,
        Guid TenantId,
        Guid DepartmentId,
        Guid TenantAdminId,
        Guid Drive1Id,
        Guid Drive2Id);

    private static SeedData SeedTwoProviders(long drive1Bytes = 10 * GB, long drive2Bytes = 10 * GB)
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var tenantAdminId = Guid.NewGuid();
        var drive1Id = Guid.NewGuid();
        var drive2Id = Guid.NewGuid();

        db.StorageProviders.AddRange(
            new StorageProvider
            {
                Id = drive1Id,
                Name = "Google Drive Primary 3",
                Type = StorageProviderType.GoogleDrive,
                TotalCapacityBytes = 50 * GB,
                IsActive = true,
                CreatedAt = Drive1CreatedAt,
                ConfigEncrypted = string.Empty
            },
            new StorageProvider
            {
                Id = drive2Id,
                Name = "Google Drive Primary",
                Type = StorageProviderType.GoogleDrive,
                TotalCapacityBytes = 50 * GB,
                IsActive = true,
                CreatedAt = Drive2CreatedAt,
                ConfigEncrypted = string.Empty
            });

        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACME", drive1Bytes + drive2Bytes));
        db.Departments.Add(new Department(deptId, tenantId, "Huy123", "HUY123") { QuotaBytes = 0 });
        db.Users.Add(new User(tenantId, null, "ta@acme.test", "Tenant", "Admin", null) { Id = tenantAdminId });

        var alloc1 = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId,
            StorageProviderId = drive1Id,
            GrantedBytes = drive1Bytes,
            CreatedAt = Drive1CreatedAt
        };
        alloc1.RootAllocationId = alloc1.Id;

        var alloc2 = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId,
            StorageProviderId = drive2Id,
            GrantedBytes = drive2Bytes,
            CreatedAt = Drive2CreatedAt
        };
        alloc2.RootAllocationId = alloc2.Id;

        db.QuotaAllocations.AddRange(alloc1, alloc2);
        db.SaveChanges();

        return new SeedData(db, tenantId, deptId, tenantAdminId, drive1Id, drive2Id);
    }

    private static AllocateDepartmentStorageQuotaCommandHandler CreateHandler(
        AppDbContext db,
        Guid userId,
        Guid tenantId,
        Mock<IAccountFolderProvisioningService>? provisioning = null)
    {
        var currentUser = Mock.Of<ICurrentUserService>(c =>
            c.UserId == userId &&
            c.Role == "TenantAdmin" &&
            c.TenantId == tenantId &&
            c.IsAuthenticated == true);

        var lockMonitor = new Mock<IQuotaLockMonitor>();
        lockMonitor
            .Setup(m => m.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LockReevaluationResult(new HashSet<Guid>()));

        return new AllocateDepartmentStorageQuotaCommandHandler(
            db,
            currentUser,
            new QuotaAllocationService(db),
            lockMonitor.Object,
            provisioning?.Object);
    }

    [Fact]
    public async Task AllocateDepartmentQuota_WithSpecificProvider_AllocatesFromChosenDrive_AndReturnsAllocations()
    {
        var s = SeedTwoProviders(drive1Bytes: 10 * GB, drive2Bytes: 10 * GB);
        var provisioning = new Mock<IAccountFolderProvisioningService>();
        var handler = CreateHandler(s.Db, s.TenantAdminId, s.TenantId, provisioning);

        // Cấp 4 GB và chỉ định trích từ Drive 2 (mới hơn, không phải Drive 1 FIFO)
        var result = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 4 * GB, s.Drive2Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value!.StorageQuotaBytes.Should().Be(4 * GB);
        result.Value.Allocations.Should().ContainSingle();
        result.Value.Allocations[0].StorageProviderId.Should().Be(s.Drive2Id);
        result.Value.Allocations[0].StorageProviderName.Should().Be("Google Drive Primary");
        result.Value.Allocations[0].GrantedBytes.Should().Be(4 * GB);

        var tenantDrive1 = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == s.Drive1Id);
        var tenantDrive2 = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == s.Drive2Id);

        tenantDrive1.AllocatedToChildrenBytes.Should().Be(0);
        tenantDrive2.AllocatedToChildrenBytes.Should().Be(4 * GB);

        var audit = await s.Db.AuditLogs.SingleAsync();
        audit.Details.Should().Contain("Google Drive Primary");
        provisioning.Verify(
            p => p.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.Department, s.DepartmentId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task AllocateDepartmentQuota_WithInsufficientChosenProvider_FailsEvenWhenTotalTenantFreeIsEnough()
    {
        // Drive 1 còn 10 GB, Drive 2 chỉ còn 2 GB (tổng unallocated 12 GB).
        var s = SeedTwoProviders(drive1Bytes: 10 * GB, drive2Bytes: 2 * GB);
        var handler = CreateHandler(s.Db, s.TenantAdminId, s.TenantId);

        // Yêu cầu cấp 5 GB từ Drive 2 → phải báo lỗi vì Drive 2 chỉ còn 2 GB
        var result = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 5 * GB, s.Drive2Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không đủ dung lượng khả dụng");

        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        dept!.QuotaBytes.Should().Be(0);
    }

    [Fact]
    public async Task AllocateDepartmentQuota_WithUnknownProviderForTenant_Fails()
    {
        var s = SeedTwoProviders();
        var handler = CreateHandler(s.Db, s.TenantAdminId, s.TenantId);

        var result = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 2 * GB, Guid.NewGuid()),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không có hạn mức khả dụng trong tổ chức");
    }

    [Fact]
    public async Task AllocateDepartmentQuota_DecreaseFromSpecificProvider_ReducesChosenDrive()
    {
        var s = SeedTwoProviders(drive1Bytes: 10 * GB, drive2Bytes: 10 * GB);
        var handler = CreateHandler(s.Db, s.TenantAdminId, s.TenantId);

        // Cấp 3 GB từ Drive 1, rồi cấp thêm thành 8 GB (+5 GB) từ Drive 2
        var first = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 3 * GB, s.Drive1Id),
            CancellationToken.None);
        first.IsSuccess.Should().BeTrue(first.Error);

        var second = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 8 * GB, s.Drive2Id),
            CancellationToken.None);
        second.IsSuccess.Should().BeTrue(second.Error);

        // Giảm xuống còn 6 GB (-2 GB) và chỉ định hoàn trả về Drive 1
        var third = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 6 * GB, s.Drive1Id),
            CancellationToken.None);

        third.IsSuccess.Should().BeTrue(third.Error);
        third.Value!.StorageQuotaBytes.Should().Be(6 * GB);
        third.Value.Allocations.Single(a => a.StorageProviderId == s.Drive1Id).GrantedBytes.Should().Be(1 * GB);
        third.Value.Allocations.Single(a => a.StorageProviderId == s.Drive2Id).GrantedBytes.Should().Be(5 * GB);
    }

    [Fact]
    public async Task GetDepartmentsQuery_IncludesDepartmentProviderAllocations()
    {
        var s = SeedTwoProviders(drive1Bytes: 10 * GB, drive2Bytes: 10 * GB);
        var handler = CreateHandler(s.Db, s.TenantAdminId, s.TenantId);

        await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DepartmentId, 4 * GB, s.Drive2Id),
            CancellationToken.None);

        var queryHandler = new GetDepartmentsQueryHandler(s.Db);
        var res = await queryHandler.Handle(new GetDepartmentsQuery(s.TenantId), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var deptDto = res.Value!.Single(d => d.Id == s.DepartmentId);
        deptDto.StorageQuotaBytes.Should().Be(4 * GB);
        deptDto.Allocations.Should().ContainSingle();
        deptDto.Allocations[0].StorageProviderId.Should().Be(s.Drive2Id);
        deptDto.Allocations[0].StorageProviderName.Should().Be("Google Drive Primary");
        deptDto.Allocations[0].GrantedBytes.Should().Be(4 * GB);
    }
}
