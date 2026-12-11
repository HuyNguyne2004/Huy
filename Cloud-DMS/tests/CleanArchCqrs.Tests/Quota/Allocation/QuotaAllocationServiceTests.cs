using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Unit test cho <see cref="QuotaAllocationService"/> sử dụng EF InMemory.
/// Seed StorageProvider Google (CreatedAt sớm hơn) và OneDrive.
///
/// Lưu ý: EF InMemory không hiển thị entity Added trong query cho đến khi SaveChangesAsync.
/// Mỗi bước gọi service xong phải <c>await db.SaveChangesAsync()</c> (dùng đồng bộ SaveChanges
/// để tránh UpdateAuditableEntities ghi đè CreatedAt của seed).
/// Trong thực tế, caller mở transaction và gọi SaveChanges một lần.
/// </summary>
public sealed class QuotaAllocationServiceTests
{
    private const long GB = 1024L * 1024 * 1024;

    // Các mốc thời gian cố định — gán trực tiếp, tránh bị UpdateAuditableEntities ghi đè
    private static readonly DateTime GoogleCreatedAt   = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OneDriveCreatedAt = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    // ── Seed helpers ─────────────────────────────────────────────────────────

    private sealed class TestState
    {
        public AppDbContext Db          { get; init; } = null!;
        public Guid TenantId            { get; init; }
        public Guid DepartmentId        { get; init; }
        public Guid UserId              { get; init; }
        public Guid GoogleProviderId    { get; init; }
        public Guid OneDriveProviderId  { get; init; }
    }

    /// <summary>
    /// Tạo DB InMemory với Google và OneDrive, tenant, dept, user.
    /// Dùng SaveChanges (đồng bộ) để giữ nguyên CreatedAt tuỳ chỉnh.
    /// </summary>
    private static TestState SeedFull(
        long googleGranted   = 1 * (1024L * 1024 * 1024),
        long oneDriveGranted = 19 * (1024L * 1024 * 1024),
        long googleCap       = 20 * (1024L * 1024 * 1024),
        long oneDriveCap     = 20 * (1024L * 1024 * 1024))
    {
        var db          = TestDbContextFactory.Create();
        var tenantId    = Guid.NewGuid();
        var deptId      = Guid.NewGuid();
        var userId      = Guid.NewGuid();
        var googleId    = Guid.NewGuid();
        var oneDriveId  = Guid.NewGuid();

        db.StorageProviders.AddRange(
            new StorageProvider { Id = googleId,   Name = "Google",   TotalCapacityBytes = googleCap,   IsActive = true, CreatedAt = GoogleCreatedAt,   ConfigEncrypted = string.Empty },
            new StorageProvider { Id = oneDriveId, Name = "OneDrive", TotalCapacityBytes = oneDriveCap, IsActive = true, CreatedAt = OneDriveCreatedAt, ConfigEncrypted = string.Empty });

        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACME", 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "u@x.test", "A", "B", null) { Id = userId });

        // Phân bổ cấp Tenant — CreatedAt được giữ nhờ SaveChanges đồng bộ
        var gAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = googleId, GrantedBytes = googleGranted, CreatedAt = GoogleCreatedAt
        };
        gAlloc.RootAllocationId = gAlloc.Id;

        var odAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = oneDriveId, GrantedBytes = oneDriveGranted, CreatedAt = OneDriveCreatedAt
        };
        odAlloc.RootAllocationId = odAlloc.Id;

        db.QuotaAllocations.AddRange(gAlloc, odAlloc);
        db.SaveChanges(); // đồng bộ → không ghi đè CreatedAt

        return new TestState
        {
            Db = db, TenantId = tenantId, DepartmentId = deptId, UserId = userId,
            GoogleProviderId = googleId, OneDriveProviderId = oneDriveId
        };
    }

    private static QuotaAllocationService Svc(AppDbContext db) => new(db);

    // ── Tests ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(12)]
    public async Task ReclaimEmployee_PreservesChargedDataAndReturnsUnusedQuota(int usedGiB)
    {
        var state = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        using var db = state.Db;
        var service = Svc(db);
        await service.GrantAsync(QuotaOwnerKind.Department, state.DepartmentId, 10 * GB, null, default);
        await db.SaveChangesAsync();
        await service.GrantAsync(QuotaOwnerKind.User, state.UserId, 10 * GB, null, default);
        await db.SaveChangesAsync();
        var source = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.User);
        source.UsedBytes = usedGiB * GB;
        db.FileEntries.Add(new FileEntry { TenantId = state.TenantId, OwnerId = state.UserId,
            Name = "retained.zip", StorageKey = "retained", QuotaAllocationId = source.Id });
        await db.SaveChangesAsync();
        var result = await service.ReclaimEmployeeAsync(state.UserId, state.DepartmentId, default);
        await db.SaveChangesAsync();
        var free = Math.Max(0, 10 - usedGiB) * GB;
        Assert.Equal(free, result.ReturnedQuotaBytes);
        var parent = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.Department);
        Assert.Equal(free, parent.GrantedBytes - parent.AllocatedToChildrenBytes);
        var shared = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.DepartmentShared);
        Assert.Equal(usedGiB * GB, shared.UsedBytes);
        Assert.Equal(10 * GB - free, shared.GrantedBytes);
        Assert.Equal(shared.Id, (await db.FileEntries.SingleAsync()).QuotaAllocationId);
        Assert.Equal(source.StorageProviderId, shared.StorageProviderId);
        Assert.Equal(source.RootAllocationId, shared.RootAllocationId);
        var repeated = await service.ReclaimEmployeeAsync(state.UserId, state.DepartmentId, default);
        Assert.Equal(0, repeated.ReturnedQuotaBytes);

        if (free > 0)
        {
            var next = new User(state.TenantId, state.DepartmentId, "next@test.example", "Next", "Employee", null);
            db.Users.Add(next); await db.SaveChangesAsync();
            await service.SetTotalAsync(QuotaOwnerKind.User, next.Id, free, default);
            await db.SaveChangesAsync();
            Assert.Equal(free, (await db.UserStorageQuotas.SingleAsync(q => q.UserId == next.Id)).QuotaBytes);
        }
    }

    [Fact]
    public async Task ReclaimedQuotaCanFundAnActualEmployeeInvitation()
    {
        var state = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        using var db = state.Db;
        var service = Svc(db);
        await service.GrantAsync(QuotaOwnerKind.Department, state.DepartmentId, 10 * GB, null, default); await db.SaveChangesAsync();
        await service.GrantAsync(QuotaOwnerKind.User, state.UserId, 10 * GB, null, default); await db.SaveChangesAsync();
        await service.ReclaimEmployeeAsync(state.UserId, state.DepartmentId, default); await db.SaveChangesAsync();
        db.Roles.Add(new Role(Guid.NewGuid(), "Employee", "Employee")); await db.SaveChangesAsync();
        var actor = new Moq.Mock<CleanArchCqrs.Application.Common.Interfaces.ICurrentUserService>();
        actor.Setup(x => x.Role).Returns("SystemAdmin");
        actor.Setup(x => x.UserId).Returns(state.UserId);
        var handler = new CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee.CreateEmployeeCommandHandler(
            db, Moq.Mock.Of<CleanArchCqrs.Application.Common.Interfaces.IEmailService>(), actor.Object,
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(), service,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee.CreateEmployeeCommandHandler>.Instance);
        var result = await handler.Handle(new() { DepartmentId = state.DepartmentId, Email = "invite@test.example",
            FirstName = "New", LastName = "Employee", StorageQuotaBytes = 8 * GB }, default);
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(8 * GB, (await db.UserStorageQuotas.SingleAsync(q => q.UserId == result.Value!.User.Id)).QuotaBytes);
    }

    [Fact]
    public async Task ReclamationReturnsFreeQuotaToItsOriginalProvider()
    {
        var state = SeedFull(); using var db = state.Db; var service = Svc(db);
        await service.GrantAsync(QuotaOwnerKind.Department, state.DepartmentId, 10 * GB, null, default); await db.SaveChangesAsync();
        await service.GrantAsync(QuotaOwnerKind.User, state.UserId, 10 * GB, null, default); await db.SaveChangesAsync();
        var leaves = await db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.User).ToArrayAsync();
        foreach (var leaf in leaves) leaf.UsedBytes = leaf.StorageProviderId == state.GoogleProviderId ? GB : 2 * GB;
        await db.SaveChangesAsync();
        var result = await service.ReclaimEmployeeAsync(state.UserId, state.DepartmentId, default); await db.SaveChangesAsync();
        Assert.Equal(7 * GB, result.ReturnedQuotaBytes);
        var parents = await db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.Department).ToArrayAsync();
        Assert.Equal(0, parents.Single(a => a.StorageProviderId == state.GoogleProviderId).GrantedBytes
            - parents.Single(a => a.StorageProviderId == state.GoogleProviderId).AllocatedToChildrenBytes);
        Assert.Equal(7 * GB, parents.Single(a => a.StorageProviderId == state.OneDriveProviderId).GrantedBytes
            - parents.Single(a => a.StorageProviderId == state.OneDriveProviderId).AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task ReclamationIncludesUnsavedSharedLinkMaterialization()
    {
        var state = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        using var db = state.Db; var service = Svc(db);
        await service.GrantAsync(QuotaOwnerKind.Department, state.DepartmentId, 10 * GB, null, default); await db.SaveChangesAsync();
        await service.GrantAsync(QuotaOwnerKind.User, state.UserId, 10 * GB, null, default); await db.SaveChangesAsync();
        var source = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.User);
        source.UsedBytes = 5 * GB;
        var file = new FileEntry { TenantId = state.TenantId, OwnerId = state.UserId, QuotaAllocationId = source.Id,
            Name = "linked.zip", StorageKey = "linked", SizeBytes = 2 * GB };
        db.FileEntries.Add(file); await db.SaveChangesAsync();
        await service.MoveFileQuotaAsync(QuotaOwnerKind.User, state.UserId, QuotaOwnerKind.DepartmentShared,
            state.DepartmentId, new[] { file.Id }, default);
        // The offboarding caller intentionally commits materialization and reclamation together.
        var result = await service.ReclaimEmployeeAsync(state.UserId, state.DepartmentId, default);
        await db.SaveChangesAsync();
        Assert.Equal(5 * GB, result.ReturnedQuotaBytes);
        var shared = Assert.Single(await db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.DepartmentShared).ToArrayAsync());
        Assert.Equal(5 * GB, shared.GrantedBytes);
        Assert.Equal(5 * GB, shared.UsedBytes);
        Assert.Equal(shared.Id, file.QuotaAllocationId);
    }

    [Fact]
    public async Task GrantTenant_TwiceOnSameProvider_MergesIntoOneAllocation()
    {
        var db = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider { Id = providerId, Name = "G", TotalCapacityBytes = 20 * GB, IsActive = true, ConfigEncrypted = string.Empty });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var svc = Svc(db);
        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 4 * GB, providerId, CancellationToken.None);
        await db.SaveChangesAsync();

        var firstCreatedAt = (await db.QuotaAllocations.SingleAsync()).CreatedAt;

        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 6 * GB, providerId, CancellationToken.None);
        await db.SaveChangesAsync();

        var rows = await db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId)
            .ToListAsync();
        Assert.Single(rows);
        Assert.Equal(10 * GB, rows[0].GrantedBytes);
        Assert.Equal(firstCreatedAt, rows[0].CreatedAt); // CreatedAt không đổi lần thứ hai
    }

    [Fact]
    public async Task GrantTenant_InactiveProvider_Throws()
    {
        var db = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider { Id = providerId, Name = "G", TotalCapacityBytes = 20 * GB, IsActive = false, ConfigEncrypted = string.Empty });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).GrantAsync(QuotaOwnerKind.Tenant, tenantId, GB, providerId, CancellationToken.None));
        Assert.Contains("vô hiệu hoá", ex.Message);
    }

    [Fact]
    public async Task GrantTenant_ExceedsProviderAvailable_Throws()
    {
        // cap 10 GB; tenant1 đã cấp 8 GB; tenant2 xin 3 GB → available = 2 GB → lỗi
        var db         = TestDbContextFactory.Create();
        var tenant1Id  = Guid.NewGuid();
        var tenant2Id  = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider { Id = providerId, Name = "G", TotalCapacityBytes = 10 * GB, IsActive = true, ConfigEncrypted = string.Empty });
        db.Tenants.AddRange(new Tenant(tenant1Id, "T1", "T1", 0), new Tenant(tenant2Id, "T2", "T2", 0));

        var existing = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant1Id, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenant1Id, StorageProviderId = providerId, GrantedBytes = 8 * GB };
        existing.RootAllocationId = existing.Id;
        db.QuotaAllocations.Add(existing);
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).GrantAsync(QuotaOwnerKind.Tenant, tenant2Id, 3 * GB, providerId, CancellationToken.None));
        Assert.Contains("chỉ còn", ex.Message);
    }

    [Fact]
    public async Task GrantTenant_WithoutProvider_Throws()
    {
        var db = TestDbContextFactory.Create();
        db.Tenants.Add(new Tenant(Guid.NewGuid(), "T", "T1", 0));
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).GrantAsync(QuotaOwnerKind.Tenant, Guid.NewGuid(), GB, null, CancellationToken.None));
        Assert.Contains("Tenant phải chọn", ex.Message);
    }

    [Fact]
    public async Task GrantDepartment_SplitsAcrossTenantParts_AndUpdatesAggregates()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        var change = await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(0, change.OldTotalBytes);
        Assert.Equal(20 * GB, change.NewTotalBytes);

        // 2 phần dept: G 1 GB + OD 19 GB
        var deptRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .ToListAsync();
        Assert.Equal(2, deptRows.Count);
        Assert.Equal(20 * GB, deptRows.Sum(r => r.GrantedBytes));

        // Department.QuotaBytes đồng bộ
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(20 * GB, dept!.QuotaBytes);

        // Tenant AllocatedToChildren tăng
        var tenantRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == s.TenantId)
            .ToListAsync();
        Assert.Equal(20 * GB, tenantRows.Sum(r => r.AllocatedToChildrenBytes));
    }

    [Fact]
    public async Task GrantUser_UsesDepartmentParts_KeepsRootOrder()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        // Cấp 20 GB cho dept
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Cấp 5 GB cho user
        var change = await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(5 * GB, change.NewTotalBytes);

        var userRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId)
            .ToListAsync();
        Assert.Equal(5 * GB, userRows.Sum(r => r.GrantedBytes));

        // UserStorageQuota đồng bộ
        var quota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(quota);
        Assert.Equal(5 * GB, quota!.QuotaBytes);
    }

    [Fact]
    public async Task SetTotal_Decrease_TakesLatestFirst_ReturnsBytesToParent()
    {
        // Dept 1 GB Google + 19 GB OneDrive (total 20 GB); SetTotal 10 GB → giảm 10 GB LIFO (OneDrive trước)
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var change = await svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(20 * GB, change.OldTotalBytes);
        Assert.Equal(10 * GB, change.NewTotalBytes);

        // LIFO: OneDrive bị giảm trước → 19 → 9
        var deptRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .ToListAsync();
        var odDeptRow = deptRows.Single(r => r.StorageProviderId == s.OneDriveProviderId);
        Assert.Equal(9 * GB, odDeptRow.GrantedBytes);

        // Phần cha Tenant OneDrive AllocatedToChildren giảm 10 GB
        var odTenantRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == s.TenantId
            && a.StorageProviderId == s.OneDriveProviderId);
        Assert.Equal(9 * GB, odTenantRow.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task SetTotal_BelowUsed_IsRejectedWithFloorMessage()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Đặt UsedBytes = 15 GB
        var deptRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId);
        deptRow.UsedBytes = 15 * GB;
        await s.Db.SaveChangesAsync();

        // SetTotal 10 GB < UsedBytes 15 GB → phải bị chặn, floor = 15 GB
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, CancellationToken.None));
        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.Department, 15 * GB), ex.Message);
        Assert.EndsWith("Hãy giảm hạn mức của nhân viên hoặc Kho chung trước.", ex.Message);

        // Phần không đổi
        Assert.Equal(20 * GB, (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).GrantedBytes);
    }

    [Fact]
    public async Task SetTotal_DepartmentBelowAllocatedToUsers_IsRejected()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 15 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // SetTotal dept 10 GB < AllocatedToChildren 15 GB → bị chặn, floor = 15 GB
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, CancellationToken.None));
        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.Department, 15 * GB), ex.Message);
        Assert.EndsWith("Hãy giảm hạn mức của nhân viên hoặc Kho chung trước.", ex.Message);

        // Phần User không đổi
        var userTotal = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId)
            .SumAsync(a => a.GrantedBytes);
        Assert.Equal(15 * GB, userTotal);

        // Phần Dept không đổi
        Assert.Equal(20 * GB, (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).GrantedBytes);
    }

    [Fact]
    public async Task GrantDepartmentShared_UpdatesSharedQuotaBytes()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(5 * GB, dept!.SharedQuotaBytes);
    }

    [Fact]
    public async Task GrantUser_WhenDepartmentHasNoFreeQuota_ThrowsVietnameseMessage()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.GrantAsync(QuotaOwnerKind.User, s.UserId, GB, null, CancellationToken.None));
        Assert.Contains("Cấp trên", ex.Message);
    }

    [Fact]
    public async Task Reduce_MoreThanTotal_ThrowsBusinessRule()
    {
        var s   = SeedFull(googleGranted: 5 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 6 * GB, CancellationToken.None));
        Assert.Contains("Mức thấp nhất", ex.Message);
    }

    [Fact]
    public async Task TransferOwner_UserToShared_MergesSameProvider_RepointsFiles_UpdatesAggregates()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        // Cấp 8 GB cho dept → 5 GB cho user, 3 GB cho DepartmentShared
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 8 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Cấp 3 GB cho DepartmentShared từ phần Dept còn lại (8 - 5 = 3 GB free)
        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 3 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Thêm file trỏ vào phần User
        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        s.Db.FileEntries.Add(new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = s.TenantId, OwnerId = s.UserId,
            Name = "f.bin", StorageKey = "k", ContentType = "application/octet-stream",
            QuotaAllocationId = userAlloc.Id
        });
        await s.Db.SaveChangesAsync();

        // Chuyển quyền sở hữu User → DepartmentShared
        await svc.TransferOwnerAsync(QuotaOwnerKind.User, s.UserId, QuotaOwnerKind.DepartmentShared, s.DepartmentId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // User quota = 0
        var userQuota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(userQuota);
        Assert.Equal(0, userQuota!.QuotaBytes);

        // DepartmentShared tổng = 3 + 5 = 8 GB
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(8 * GB, dept!.SharedQuotaBytes);

        // File đã được trỏ sang phần DepartmentShared
        var sharedAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.DepartmentShared && a.OwnerId == s.DepartmentId);
        var file = await s.Db.FileEntries.FirstAsync(f => f.OwnerId == s.UserId);
        Assert.Equal(sharedAlloc.Id, file.QuotaAllocationId);

        // Không còn phần User
        Assert.False(await s.Db.QuotaAllocations.AnyAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId));
    }

    [Fact]
    public async Task SetTotal_ForTenant_ThrowsBusinessRule()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).SetTotalAsync(QuotaOwnerKind.Tenant, tenantId, 5 * GB, CancellationToken.None));
        Assert.Contains("Tenant", ex.Message);
    }

    [Fact]
    public async Task Reduce_UserBelowUsed_IsRejected_NothingChanges()
    {
        // User granted 10GB, Used 8GB; ReduceAsync(User, 7GB) → bị chặn vì free chỉ còn 2GB.
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Set UsedBytes = 8 GB
        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        userAlloc.UsedBytes = 8 * GB;
        await s.Db.SaveChangesAsync();

        // Giảm 7 GB > free 2 GB → phải bị chặn, floor = 8 GB
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceAsync(QuotaOwnerKind.User, s.UserId, 7 * GB, CancellationToken.None));
        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.User, 8 * GB), ex.Message);

        // GrantedBytes và AllocatedToChildrenBytes không đổi
        var userAllocAfter = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        Assert.Equal(10 * GB, userAllocAfter.GrantedBytes);
        Assert.Equal(8 * GB, userAllocAfter.UsedBytes);

        var deptAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId);
        Assert.Equal(10 * GB, deptAlloc.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task Reduce_TenantBelowAllocatedToDepartments_IsRejected()
    {
        // Tenant 20GB đã chia toàn bộ 20GB cho Department → reducible = 0, bất kỳ giảm nào cũng bị chặn.
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Tenant đã chia toàn bộ → ReduceAsync(Tenant, 15 GB) phải bị chặn, floor = 20 GB
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 15 * GB, CancellationToken.None));
        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.Tenant, 20 * GB), ex.Message);
        Assert.EndsWith("Hãy giảm hạn mức của các phòng ban trước.", ex.Message);

        // Dept total inaccessible via SumAsync after throw without SaveChanges (EF InMemory quirk),
        // but no writes occur before the throw so dept is structurally unchanged.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TenantReduction_ProtectsDepartmentGrants_WhenCachedParentCountersAreStale(bool splitProviders)
    {
        var s = SeedFull(googleGranted: (splitProviders ? 10 : 20) * GB, oneDriveGranted: (splitProviders ? 10 : 0) * GB);
        var svc = Svc(s.Db);
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 15 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        var roots = await s.Db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.Tenant).ToListAsync();
        foreach (var root in roots) root.AllocatedToChildrenBytes = 0;
        await s.Db.SaveChangesAsync();
        var before = roots.ToDictionary(a => a.Id, a => (a.GrantedBytes, a.Version));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            svc.ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 5 * GB + 1, CancellationToken.None));

        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.Tenant, 15 * GB), ex.Message);
        Assert.All(roots, a => Assert.Equal(before[a.Id], (a.GrantedBytes, a.Version)));
        Assert.Equal(15 * GB, (await s.Db.Departments.FindAsync(s.DepartmentId))!.QuotaBytes);
    }

    [Fact]
    public async Task TenantReduction_ProtectsRecordedDepartmentBudget_WhenAllocationRowsAreMissing()
    {
        var s = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var department = await s.Db.Departments.FindAsync(s.DepartmentId);
        department!.QuotaBytes = 15 * GB;
        await s.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Svc(s.Db).ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 6 * GB, CancellationToken.None));
        Assert.Equal(20 * GB, await s.Db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.Tenant).SumAsync(a => a.GrantedBytes));
        Assert.Equal(15 * GB, department.QuotaBytes);
    }

    [Fact]
    public async Task TenantReduction_100To20With50AssignedIsDenied_OnlyUnassigned50CanBeReturned()
    {
        var s = SeedFull(googleGranted: 100 * GB, oneDriveGranted: 0, googleCap: 100 * GB);
        var svc = Svc(s.Db);
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 50 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        var root = await s.Db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.GrantedBytes > 0);
        root.AllocatedToChildrenBytes = 0;
        await s.Db.SaveChangesAsync();
        var query = new Application.Features.SystemAdmin.Queries.GetTenantStorageQuota.GetTenantStorageQuotaQueryHandler(s.Db, svc);
        var dto = await query.Handle(new(s.TenantId), CancellationToken.None);
        Assert.Equal(50 * GB, dto!.MinimumQuotaBytes);
        Assert.Equal(50 * GB, await svc.GetReducibleBytesAsync(QuotaOwnerKind.Tenant, s.TenantId, CancellationToken.None));

        await Assert.ThrowsAsync<BusinessRuleException>(() => svc.ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 80 * GB, CancellationToken.None));
        Assert.Equal(100 * GB, root.GrantedBytes);
        var change = await svc.ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 50 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        Assert.Equal(50 * GB, change.NewTotalBytes);
        Assert.Equal(50 * GB, (await s.Db.Departments.FindAsync(s.DepartmentId))!.QuotaBytes);
        Assert.Equal(0, await svc.GetReducibleBytesAsync(QuotaOwnerKind.Tenant, s.TenantId, CancellationToken.None));
        await Assert.ThrowsAsync<BusinessRuleException>(() => svc.ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 1, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DepartmentReduction_ProtectsEmployeeAndSharedGrants_WithStaleCounters(bool byProvider)
    {
        var s = SeedFull(googleGranted: 100 * GB, oneDriveGranted: 0, googleCap: 100 * GB);
        var svc = Svc(s.Db);
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 100 * GB, null, default);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 30 * GB, null, default);
        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 20 * GB, null, default);
        await s.Db.SaveChangesAsync();
        var allocation = await s.Db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.Department);
        allocation.AllocatedToChildrenBytes = 0;
        await s.Db.SaveChangesAsync();
        var version = allocation.Version;
        Task<QuotaAllocationChange> Reduce(long bytes) => byProvider
            ? svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, s.DepartmentId, s.GoogleProviderId, bytes, default)
            : svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, bytes, default);

        await Assert.ThrowsAsync<BusinessRuleException>(() => Reduce(80 * GB));
        Assert.Equal(100 * GB, allocation.GrantedBytes);
        Assert.Equal(version, allocation.Version);
        Assert.Equal(50 * GB, await svc.GetReducibleBytesAsync(QuotaOwnerKind.Department, s.DepartmentId, default));
        Assert.Equal(50 * GB, (await svc.GetReducibleByProviderAsync(QuotaOwnerKind.Department, s.DepartmentId, default))[s.GoogleProviderId]);
        await Reduce(50 * GB);
        await s.Db.SaveChangesAsync();
        Assert.Equal(50 * GB, allocation.GrantedBytes);
        Assert.Equal(30 * GB, await s.Db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.User).SumAsync(a => a.GrantedBytes));
        Assert.Equal(20 * GB, (await s.Db.Departments.FindAsync(s.DepartmentId))!.SharedQuotaBytes);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reduce(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DepartmentReduction_ProtectsLegacyEmployeeAndSharedBudgets_WithoutChildRows(bool byProvider)
    {
        var s = SeedFull(googleGranted: 100 * GB, oneDriveGranted: 0, googleCap: 100 * GB);
        var svc = Svc(s.Db);
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 100 * GB, null, default);
        (await s.Db.Departments.FindAsync(s.DepartmentId))!.SharedQuotaBytes = 20 * GB;
        s.Db.UserStorageQuotas.Add(new UserStorageQuota { Id = Guid.NewGuid(), UserId = s.UserId, DepartmentId = s.DepartmentId, QuotaBytes = 30 * GB });
        await s.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => byProvider
            ? svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, s.DepartmentId, s.GoogleProviderId, 80 * GB, default)
            : svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 80 * GB, default));
        Assert.Equal(50 * GB, await svc.GetReducibleBytesAsync(QuotaOwnerKind.Department, s.DepartmentId, default));
        Assert.Equal(100 * GB, (await s.Db.Departments.FindAsync(s.DepartmentId))!.QuotaBytes);
    }

    [Fact]
    public async Task Grant_ToChild_WhenParentOverAllocated_Rejected()
    {
        // Dept 10GB đã chia 10GB, giảm Dept còn 5GB;
        // SetTotal(User khác, 1GB) → BusinessRuleException "Cấp trên không còn đủ hạn mức để cấp thêm."
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Mô phỏng dept bị over-allocated (ví dụ do migration/bug) bằng cách ghi thẳng vào DB,
        // thay vì dùng SetTotalAsync (nay đã bị chặn bởi floor check).
        var deptRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId);
        deptRow.GrantedBytes = 5 * GB;
        await s.Db.SaveChangesAsync();

        // Tạo user2 và cấp 1 GB → phải thất bại vì Dept free = 5 - 10 = âm (< 0)
        var user2Id = Guid.NewGuid();
        s.Db.Users.Add(new User(s.TenantId, s.DepartmentId, "u2@x.test", "B", "C", null) { Id = user2Id });
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.GrantAsync(QuotaOwnerKind.User, user2Id, GB, null, CancellationToken.None));
        Assert.Contains("Cấp trên", ex.Message);
    }

    [Fact]
    public async Task TransferOwner_UserToShared_NoExistingPart_ReownsRow()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var userAllocId = (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId)).Id;

        // DepartmentShared chưa có phần nào → đổi chủ
        await svc.TransferOwnerAsync(QuotaOwnerKind.User, s.UserId, QuotaOwnerKind.DepartmentShared, s.DepartmentId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Phần cũ đã đổi owner, không xoá
        var reowned = await s.Db.QuotaAllocations.FindAsync(userAllocId);
        Assert.NotNull(reowned);
        Assert.Equal(QuotaOwnerKind.DepartmentShared, reowned!.OwnerKind);
        Assert.Equal(s.DepartmentId, reowned.OwnerId);
        Assert.Equal(5 * GB, reowned.GrantedBytes);

        // Department.SharedQuotaBytes = 5 GB
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(5 * GB, dept!.SharedQuotaBytes);
    }

    // ── Task-1: New tests ────────────────────────────────────────────────────

    /// <summary>
    /// Khi chuyển User → User, UsedBytes của người nhận phải được cập nhật.
    /// </summary>
    [Fact]
    public async Task TransferOwner_UserToUser_SyncsReceiverUsedBytes()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        // Tạo user B trong cùng phòng ban
        var userBId = Guid.NewGuid();
        s.Db.Users.Add(new User(s.TenantId, s.DepartmentId, "b@x.test", "B", "B", null) { Id = userBId });
        s.Db.SaveChanges();

        // Cấp 20 GB cho dept
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Cấp 5 GB cho user A, 2 GB cho user B
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, userBId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Đặt UsedBytes thủ công
        var aAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        aAlloc.UsedBytes = 3 * GB;

        var bAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == userBId);
        bAlloc.UsedBytes = 1 * GB;

        // Đảm bảo UserStorageQuota cho B tồn tại
        s.Db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userBId, DepartmentId = s.DepartmentId,
            QuotaBytes = 2 * GB, UsedBytes = 1 * GB
        });
        s.Db.SaveChanges();

        // Chuyển A → B
        await svc.TransferOwnerAsync(QuotaOwnerKind.User, s.UserId, QuotaOwnerKind.User, userBId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // A: 0/0
        var aQuota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(aQuota);
        Assert.Equal(0, aQuota!.QuotaBytes);
        Assert.Equal(0, aQuota.UsedBytes);

        // B: Granted = 7 GB, Used = 4 GB
        var bQuota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == userBId);
        Assert.NotNull(bQuota);
        Assert.Equal(7 * GB, bQuota!.QuotaBytes);
        Assert.Equal(4 * GB, bQuota.UsedBytes);
    }

    /// <summary>
    /// Chuyển quota theo file từ User sang DepartmentShared: Granted/Used giảm ở nguồn, tăng ở đích,
    /// files được trỏ lại, SharedQuotaBytes/SharedUsedBytes cập nhật, AllocatedToChildrenBytes không đổi.
    /// </summary>
    [Fact]
    public async Task MoveFileQuota_UserToShared_MovesGrantedAndUsed_RepointsFiles()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        // Cấp 20 GB cho dept, 5 GB cho user, 3 GB cho shared
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 3 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        userAlloc.UsedBytes = 3 * GB;
        s.Db.SaveChanges();

        // Dept AllocatedToChildrenBytes trước
        var deptAllocBefore = (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).AllocatedToChildrenBytes;

        // Thêm 2 file 0.5 GB
        var f1Id = Guid.NewGuid();
        var f2Id = Guid.NewGuid();
        s.Db.FileEntries.AddRange(
            new FileEntry { Id = f1Id, TenantId = s.TenantId, OwnerId = s.UserId, Name = "f1.bin", StorageKey = "k1", ContentType = "application/octet-stream", SizeBytes = GB / 2, QuotaAllocationId = userAlloc.Id },
            new FileEntry { Id = f2Id, TenantId = s.TenantId, OwnerId = s.UserId, Name = "f2.bin", StorageKey = "k2", ContentType = "application/octet-stream", SizeBytes = GB / 2, QuotaAllocationId = userAlloc.Id });
        s.Db.SaveChanges();

        var moved = await svc.MoveFileQuotaAsync(
            QuotaOwnerKind.User, s.UserId,
            QuotaOwnerKind.DepartmentShared, s.DepartmentId,
            new[] { f1Id, f2Id }, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Trả về 1 GB
        Assert.Equal(GB, moved);

        // User: Granted 4 GB / Used 2 GB
        var uAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        Assert.Equal(4 * GB, uAlloc.GrantedBytes);
        Assert.Equal(2 * GB, uAlloc.UsedBytes);

        // Shared: Granted 3+1=4 GB / Used 0+1=1 GB
        var sharedAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.DepartmentShared && a.OwnerId == s.DepartmentId);
        Assert.Equal(4 * GB, sharedAlloc.GrantedBytes);
        Assert.Equal(GB, sharedAlloc.UsedBytes);

        // Files trỏ vào shared
        var f1 = await s.Db.FileEntries.FindAsync(f1Id);
        var f2 = await s.Db.FileEntries.FindAsync(f2Id);
        Assert.Equal(sharedAlloc.Id, f1!.QuotaAllocationId);
        Assert.Equal(sharedAlloc.Id, f2!.QuotaAllocationId);

        // Dept.SharedQuotaBytes/SharedUsedBytes
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(4 * GB, dept!.SharedQuotaBytes);
        Assert.Equal(GB, dept.SharedUsedBytes);

        // AllocatedToChildrenBytes của dept không đổi
        var deptAllocAfter = (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).AllocatedToChildrenBytes;
        Assert.Equal(deptAllocBefore, deptAllocAfter);
    }

    /// <summary>
    /// File không có QuotaAllocationId được bỏ qua, hàm trả về 0, không ném lỗi.
    /// </summary>
    [Fact]
    public async Task MoveFileQuota_FileWithoutAllocation_IsSkipped()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // File không có QuotaAllocationId
        var fId = Guid.NewGuid();
        s.Db.FileEntries.Add(new FileEntry
        {
            Id = fId, TenantId = s.TenantId, OwnerId = s.UserId, Name = "f.bin",
            StorageKey = "k", ContentType = "application/octet-stream", SizeBytes = GB / 2,
            QuotaAllocationId = null
        });
        s.Db.SaveChanges();

        var moved = await svc.MoveFileQuotaAsync(
            QuotaOwnerKind.User, s.UserId,
            QuotaOwnerKind.DepartmentShared, s.DepartmentId,
            new[] { fId }, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(0L, moved);
    }

    // ── Task-4: New tests ────────────────────────────────────────────────────

    [Fact]
    public async Task SetTotal_UserOnTwoDrives_CutsOnlyFreeSpace()
    {
        // User: Google granted 1 GiB used 1 GiB, OneDrive granted 1 GiB used 307 MiB
        const long mib307 = 307L * 1024 * 1024;
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var gLeaf = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.GoogleProviderId);
        gLeaf.UsedBytes = GB;
        var odLeaf = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.OneDriveProviderId);
        odLeaf.UsedBytes = mib307;
        await s.Db.SaveChangesAsync();

        // SetTotalAsync(User, 1 GiB + 307 MiB) → thành công; reducible = 0 + (1GiB-307MiB) = 717MiB
        var change = await svc.SetTotalAsync(QuotaOwnerKind.User, s.UserId, GB + mib307, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(GB + mib307, change.NewTotalBytes);

        // Google: Granted không đổi (không có free), OneDrive giảm xuống mib307
        var gAfter = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.GoogleProviderId);
        Assert.Equal(GB, gAfter.GrantedBytes); // không đổi
        var odAfter = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.OneDriveProviderId);
        Assert.Equal(mib307, odAfter.GrantedBytes); // không còn Granted < Used
        Assert.True(odAfter.GrantedBytes >= odAfter.UsedBytes);

        // Phần Dept cha trên OneDrive: AllocatedToChildrenBytes giảm đúng 1GiB - 307MiB
        var odDeptRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == s.OneDriveProviderId);
        Assert.Equal(mib307, odDeptRow.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task SetTotal_UserBelowFloorByOneByte_Rejected()
    {
        const long mib307 = 307L * 1024 * 1024;
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var gLeaf = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.GoogleProviderId);
        gLeaf.UsedBytes = GB;
        var odLeaf = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.OneDriveProviderId);
        odLeaf.UsedBytes = mib307;
        await s.Db.SaveChangesAsync();

        // SetTotal(User, floor - 1) → BusinessRuleException, floor = 1GiB + 307MiB
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.SetTotalAsync(QuotaOwnerKind.User, s.UserId, GB + mib307 - 1, CancellationToken.None));
        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.User, GB + mib307), ex.Message);
    }

    [Fact]
    public async Task SetTotal_ExactlyToUsed_SucceedsAndLeafGrantedEqualsUsed()
    {
        // Dept 20GB, User 10GB, Used 8GB → SetTotal(User, 8GB) succeeds, Granted == Used
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var leaf = await s.Db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.User);
        leaf.UsedBytes = 8 * GB;
        await s.Db.SaveChangesAsync();

        var change = await svc.SetTotalAsync(QuotaOwnerKind.User, s.UserId, 8 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(8 * GB, change.NewTotalBytes);
        var after = await s.Db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.User);
        Assert.Equal(after.UsedBytes, after.GrantedBytes);
    }

    [Fact]
    public async Task Reduce_ParentFree_UsesMaxOfUsedAndAllocatedToChildren()
    {
        // Dept: Granted 10GiB, AllocatedToChildren 4GiB, Used 3GiB → reducible = 10-4 = 6GiB
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 4 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Dept.UsedBytes = 3GiB (nhỏ hơn AllocatedToChildren)
        var deptRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId);
        deptRow.UsedBytes = 3 * GB;
        await s.Db.SaveChangesAsync();

        // reducible = max(0, 10 - max(3,4)) = 6GiB; Reduce 6GiB phải thành công
        var change = await svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 6 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        Assert.Equal(4 * GB, change.NewTotalBytes);

        // Thêm 1 byte vào lần sau → vượt quá reducible → chặn
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 1, CancellationToken.None));
        Assert.Contains("Không thể giảm", ex.Message);
    }

    [Fact]
    public async Task GetReducibleBytes_SumsFreeAcrossParts()
    {
        // User: Google granted 1GiB used 1GiB (free=0), OneDrive granted 1GiB used 0.3GiB (free≈0.7GiB)
        const long mib300 = 300L * 1024 * 1024;
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var gLeaf = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.GoogleProviderId);
        gLeaf.UsedBytes = GB;
        var odLeaf = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.StorageProviderId == s.OneDriveProviderId);
        odLeaf.UsedBytes = mib300;
        await s.Db.SaveChangesAsync();

        var reducible = await svc.GetReducibleBytesAsync(QuotaOwnerKind.User, s.UserId, CancellationToken.None);
        Assert.Equal(GB - mib300, reducible); // 0 + (1GiB - 300MiB)
    }

    /// <summary>
    /// Khi tổng size của các file lớn hơn UsedBytes của phần nguồn, ném BusinessRuleException với HandoverMessages.QuotaInconsistent.
    /// </summary>
    [Fact]
    public async Task MoveFileQuota_BytesExceedSourceUsed_Throws()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        // UsedBytes = 1 GB (nhỏ hơn file)
        userAlloc.UsedBytes = GB;
        s.Db.SaveChanges();

        // File 2 GB > UsedBytes 1 GB
        var fId = Guid.NewGuid();
        s.Db.FileEntries.Add(new FileEntry
        {
            Id = fId, TenantId = s.TenantId, OwnerId = s.UserId, Name = "big.bin",
            StorageKey = "k", ContentType = "application/octet-stream", SizeBytes = 2 * GB,
            QuotaAllocationId = userAlloc.Id
        });
        s.Db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            svc.MoveFileQuotaAsync(
                QuotaOwnerKind.User, s.UserId,
                QuotaOwnerKind.DepartmentShared, s.DepartmentId,
                new[] { fId }, CancellationToken.None));

        Assert.Equal(HandoverMessages.QuotaInconsistent, ex.Message);
    }

    [Fact]
    public async Task SetTotal_Increase_WithSpecificProvider_TakesOnlyFromChosenProvider()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 10 * GB);
        var svc = Svc(s.Db);

        // Trước đó department đã có 2 GB từ Google (FIFO)
        await svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Nay tăng lên 7 GB nhưng chỉ định lấy phần tăng (+5 GB) từ OneDrive
        var change = await svc.SetTotalAsync(
            QuotaOwnerKind.Department, s.DepartmentId, 7 * GB, s.OneDriveProviderId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(2 * GB, change.OldTotalBytes);
        Assert.Equal(7 * GB, change.NewTotalBytes);

        var deptRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .ToListAsync();
        Assert.Equal(2 * GB, deptRows.Single(r => r.StorageProviderId == s.GoogleProviderId).GrantedBytes);
        Assert.Equal(5 * GB, deptRows.Single(r => r.StorageProviderId == s.OneDriveProviderId).GrantedBytes);

        var tenantRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == s.TenantId)
            .ToListAsync();
        Assert.Equal(2 * GB, tenantRows.Single(r => r.StorageProviderId == s.GoogleProviderId).AllocatedToChildrenBytes);
        Assert.Equal(5 * GB, tenantRows.Single(r => r.StorageProviderId == s.OneDriveProviderId).AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task SetTotal_Decrease_WithSpecificProvider_ReturnsOnlyFromChosenProvider()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 10 * GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 4 * GB, s.GoogleProviderId, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 5 * GB, s.OneDriveProviderId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Giảm tổng từ 9 GB xuống 6 GB (-3 GB) từ Google (thay vì LIFO từ OneDrive)
        var change = await svc.SetTotalAsync(
            QuotaOwnerKind.Department, s.DepartmentId, 6 * GB, s.GoogleProviderId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(9 * GB, change.OldTotalBytes);
        Assert.Equal(6 * GB, change.NewTotalBytes);

        var deptRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .ToListAsync();
        Assert.Equal(1 * GB, deptRows.Single(r => r.StorageProviderId == s.GoogleProviderId).GrantedBytes);
        Assert.Equal(5 * GB, deptRows.Single(r => r.StorageProviderId == s.OneDriveProviderId).GrantedBytes);
    }

    [Fact]
    public async Task Reduce_WithSpecificProvider_ExceedingProviderGranted_Throws()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 10 * GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 2 * GB, s.GoogleProviderId, CancellationToken.None);
        await s.Db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 5 * GB, s.OneDriveProviderId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Department chỉ có 2 GB trên Google, yêu cầu giảm 3 GB từ Google → phải chặn
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 3 * GB, s.GoogleProviderId, CancellationToken.None));
        Assert.Contains("không đủ để giảm", ex.Message);
    }

    [Fact]
    public async Task TransferOwner_Merge_RePointsFileChunks()
    {
        // Arrange: user has one allocation with two FileChunks pointing to it.
        var state = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        using var db = state.Db;
        var svc = Svc(db);
        await svc.GrantAsync(QuotaOwnerKind.Department, state.DepartmentId, 10 * GB, null, default); await db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, state.UserId, 10 * GB, null, default); await db.SaveChangesAsync();

        var srcAlloc = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.User);
        srcAlloc.UsedBytes = 4 * GB;

        var cvId = Guid.NewGuid();
        db.FileChunks.AddRange(
            new FileChunk { Id = Guid.NewGuid(), FileContentVersionId = cvId, SequenceNumber = 0, Offset = 0, SizeBytes = GB, ObjectKey = "k1", AllocationId = srcAlloc.Id, CreatedAt = DateTimeOffset.UtcNow },
            new FileChunk { Id = Guid.NewGuid(), FileContentVersionId = cvId, SequenceNumber = 1, Offset = GB,  SizeBytes = GB, ObjectKey = "k2", AllocationId = srcAlloc.Id, CreatedAt = DateTimeOffset.UtcNow }
        );
        await db.SaveChangesAsync();

        // Act: reclaim employee triggers TransferOwnerAsync which merges src into DepartmentShared.
        await svc.ReclaimEmployeeAsync(state.UserId, state.DepartmentId, default);
        await db.SaveChangesAsync();

        // Assert: both chunks now point to the DepartmentShared allocation, not the deleted user allocation.
        var dest = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.DepartmentShared);
        var chunkAllocIds = await db.FileChunks.Select(c => c.AllocationId).Distinct().ToListAsync();
        Assert.Single(chunkAllocIds);
        Assert.Equal(dest.Id, chunkAllocIds[0]);
    }
}
