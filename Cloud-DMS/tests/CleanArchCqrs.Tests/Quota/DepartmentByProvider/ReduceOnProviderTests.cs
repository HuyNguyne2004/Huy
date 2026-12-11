using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota.DepartmentByProvider;

/// <summary>
/// Unit test cho <see cref="IQuotaAllocationService.ReduceOnProviderAsync"/>.
/// Dùng EF InMemory; các test gọi <c>db.SaveChanges()</c> đồng bộ để giữ nguyên CreatedAt seed.
/// </summary>
public sealed class ReduceOnProviderTests
{
    private const long GB = 1024L * 1024 * 1024;

    private static readonly DateTime Gdp1CreatedAt = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Gdp2CreatedAt = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    // ── Seed ─────────────────────────────────────────────────────────────────

    private sealed class Ctx
    {
        public Infrastructure.Persistence.AppDbContext Db { get; init; } = null!;
        public Guid TenantId     { get; init; }
        public Guid DeptId       { get; init; }
        public Guid Gdp1Id       { get; init; }  // Google Drive Primary 1
        public Guid Gdp2Id       { get; init; }  // Google Drive Primary 2
        public Guid TenantRow1   { get; init; }  // QuotaAllocation id của tenant trên GDP1
        public Guid TenantRow2   { get; init; }  // QuotaAllocation id của tenant trên GDP2
    }

    /// <summary>
    /// Tạo tenant với 2 provider, cấp một phần cho phòng ban (GrantAsync không dùng storageProviderId
    /// nên FIFO tự chọn GDP1 trước).
    /// </summary>
    private static async Task<(Ctx ctx, QuotaAllocationService svc)> BuildAsync(
        long gdp1Granted = 10 * GB,
        long gdp2Granted = 10 * GB,
        long deptBytes   = 0)
    {
        var db        = TestDbContextFactory.Create();
        var tenantId  = Guid.NewGuid();
        var deptId    = Guid.NewGuid();
        var gdp1Id    = Guid.NewGuid();
        var gdp2Id    = Guid.NewGuid();

        db.StorageProviders.AddRange(
            new StorageProvider { Id = gdp1Id, Name = "GDP1", TotalCapacityBytes = 20 * GB, IsActive = true, CreatedAt = Gdp1CreatedAt, ConfigEncrypted = string.Empty },
            new StorageProvider { Id = gdp2Id, Name = "GDP2", TotalCapacityBytes = 20 * GB, IsActive = true, CreatedAt = Gdp2CreatedAt, ConfigEncrypted = string.Empty });

        db.Tenants.Add(new Tenant(tenantId, "T", "T", 0));
        db.Departments.Add(new Department(deptId, tenantId, "D", "D"));

        var t1 = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = gdp1Id, GrantedBytes = gdp1Granted, CreatedAt = Gdp1CreatedAt
        };
        t1.RootAllocationId = t1.Id;

        var t2 = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = gdp2Id, GrantedBytes = gdp2Granted, CreatedAt = Gdp2CreatedAt
        };
        t2.RootAllocationId = t2.Id;

        db.QuotaAllocations.AddRange(t1, t2);
        db.SaveChanges(); // đồng bộ — giữ CreatedAt

        var svc = new QuotaAllocationService(db);

        if (deptBytes > 0)
        {
            await svc.GrantAsync(QuotaOwnerKind.Department, deptId, deptBytes, null, default);
            db.SaveChanges();
        }

        var row1 = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == gdp1Id);
        var row2 = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == gdp2Id);

        return (new Ctx
        {
            Db = db, TenantId = tenantId, DeptId = deptId,
            Gdp1Id = gdp1Id, Gdp2Id = gdp2Id,
            TenantRow1 = row1.Id, TenantRow2 = row2.Id
        }, svc);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Kiểm tra bất biến cây: AllocatedToChildren của Tenant == GrantedBytes dòng phòng ban tương ứng.</summary>
    private static void AssertTreeInvariants(Infrastructure.Persistence.AppDbContext db)
    {
        var tenantRows = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant)
            .ToList();

        var deptRows = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department)
            .ToList();

        foreach (var t in tenantRows)
        {
            long expectedChildren = deptRows
                .Where(d => d.ParentAllocationId == t.Id)
                .Sum(d => d.GrantedBytes);
            Assert.Equal(expectedChildren, t.AllocatedToChildrenBytes);
        }

        // Với mỗi dòng phòng ban: AllocatedToChildren + UsedBytes <= GrantedBytes
        foreach (var d in deptRows)
        {
            Assert.True(d.AllocatedToChildrenBytes + d.UsedBytes <= d.GrantedBytes,
                $"Dòng {d.Id}: AllocatedToChildren({d.AllocatedToChildrenBytes}) + Used({d.UsedBytes}) > Granted({d.GrantedBytes})");
        }

        // Aggregate Department.QuotaBytes == sum dòng phòng ban
        var depts = db.Departments.ToList();
        foreach (var dept in depts)
        {
            long sum = deptRows.Where(r => r.OwnerId == dept.Id).Sum(r => r.GrantedBytes);
            Assert.Equal(sum, dept.QuotaBytes);
        }
    }

    // ── Tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReduceOnProvider_RemovesOnlyFromTargetProvider()
    {
        // Phòng ban nhận 12 GB: GDP1 (10 GB FIFO) + GDP2 (2 GB).
        var (ctx, svc) = await BuildAsync(gdp1Granted: 10 * GB, gdp2Granted: 10 * GB, deptBytes: 12 * GB);
        using var db = ctx.Db;

        var deptGdp1Before = db.QuotaAllocations
            .First(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id)
            .GrantedBytes;
        var deptGdp2Before = db.QuotaAllocations
            .First(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp2Id)
            .GrantedBytes;

        // Bớt 3 GB trên GDP1
        var change = await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 3 * GB, default);
        db.SaveChanges();

        var deptGdp1After = db.QuotaAllocations
            .First(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id)
            .GrantedBytes;
        var deptGdp2After = db.QuotaAllocations
            .First(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp2Id)
            .GrantedBytes;

        Assert.Equal(deptGdp1Before - 3 * GB, deptGdp1After);  // GDP1 giảm đúng
        Assert.Equal(deptGdp2Before, deptGdp2After);            // GDP2 không đổi
        Assert.Equal(change.OldTotalBytes - 3 * GB, change.NewTotalBytes);
        AssertTreeInvariants(db);
    }

    [Fact]
    public async Task ReduceOnProvider_UpdatesParentAllocatedToChildren()
    {
        var (ctx, svc) = await BuildAsync(deptBytes: 5 * GB);
        using var db = ctx.Db;

        var tenantRowBefore = db.QuotaAllocations.Find(ctx.TenantRow1)!;
        long childrenBefore = tenantRowBefore.AllocatedToChildrenBytes;

        await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 2 * GB, default);
        db.SaveChanges();

        var tenantRowAfter = db.QuotaAllocations.Find(ctx.TenantRow1)!;
        Assert.Equal(childrenBefore - 2 * GB, tenantRowAfter.AllocatedToChildrenBytes);
        AssertTreeInvariants(db);
    }

    [Fact]
    public async Task ReduceOnProvider_BlocksPartAlreadyAllocatedToChildren()
    {
        // Phòng ban nhận 10 GB trên GDP1; sau đó chia 6 GB cho user (allocatedToChildren = 6 GB).
        var (ctx, svc) = await BuildAsync(deptBytes: 10 * GB);
        using var db = ctx.Db;

        // Giả lập "đã chia 6 GB cho cấp con" bằng cách ghi thẳng vào dòng phòng ban.
        var deptRow = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        deptRow.AllocatedToChildrenBytes = 6 * GB;
        db.SaveChanges();

        // reducibleBytes = 10 − 6 − 0 = 4 GB → chỉ được bớt tối đa 4 GB
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 5 * GB, default));

        Assert.Equal(QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.Department, 6 * GB), ex.Message);

        // Không có dòng nào thay đổi
        var deptRowAfter = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        Assert.Equal(10 * GB, deptRowAfter.GrantedBytes);
        Assert.Equal(6 * GB, deptRowAfter.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task ReduceOnProvider_BlocksPartAlreadyUsed()
    {
        var (ctx, svc) = await BuildAsync(deptBytes: 10 * GB);
        using var db = ctx.Db;

        // Giả lập "đã dùng 8 GB"
        var deptRow = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        deptRow.UsedBytes = 8 * GB;
        db.SaveChanges();

        // reducibleBytes = 10 − 0 − 8 = 2 GB → 3 GB phải fail
        await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 3 * GB, default));

        var deptRowAfter = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        Assert.Equal(10 * GB, deptRowAfter.GrantedBytes); // không đổi
    }

    [Fact]
    public async Task ReduceOnProvider_AllowsReduceUpToExactFreeBytes()
    {
        var (ctx, svc) = await BuildAsync(deptBytes: 10 * GB);
        using var db = ctx.Db;

        // Dùng 3 GB, chia 2 GB → free = 10 − 2 − 3 = 5 GB
        var deptRow = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        deptRow.UsedBytes = 3 * GB;
        deptRow.AllocatedToChildrenBytes = 2 * GB;
        db.SaveChanges();

        // Bớt đúng 5 GB — không được throw
        var change = await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 5 * GB, default);
        db.SaveChanges();

        var after = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        Assert.Equal(5 * GB, after.GrantedBytes);
        AssertTreeInvariants(db);
    }

    [Fact]
    public async Task ReduceOnProvider_ZeroBytesIsNoOp()
    {
        var (ctx, svc) = await BuildAsync(deptBytes: 5 * GB);
        using var db = ctx.Db;

        var before = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department).GrantedBytes;
        var change = await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 0, default);

        Assert.Equal(before, change.NewTotalBytes);
        Assert.Empty(change.TouchedAllocationIds);
    }

    [Fact]
    public async Task ReduceOnProvider_ThrowsWhenProviderHasNoRows()
    {
        // Phòng ban không có dòng nào trên GDP2
        var (ctx, svc) = await BuildAsync(deptBytes: 5 * GB); // 5 GB nằm hoàn toàn trên GDP1
        using var db = ctx.Db;

        await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp2Id, 1 * GB, default));
    }

    [Fact]
    public async Task ReduceOnProvider_DoesNotAffectOtherProviderAfterMultipleCalls()
    {
        // Phòng ban nhận 12 GB: GDP1 (10 GB) + GDP2 (2 GB).
        var (ctx, svc) = await BuildAsync(deptBytes: 12 * GB);
        using var db = ctx.Db;

        // Bớt 1 GB trên GDP2 rồi bớt 2 GB trên GDP1 trong cùng UoW (chưa SaveChanges giữa chừng)
        await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp2Id, 1 * GB, default);
        await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 2 * GB, default);
        db.SaveChanges();

        var deptGdp1 = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id).GrantedBytes;
        var deptGdp2 = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp2Id).GrantedBytes;

        Assert.Equal(8 * GB, deptGdp1);  // 10 − 2
        Assert.Equal(1 * GB, deptGdp2);  // 2 − 1
        AssertTreeInvariants(db);
    }

    [Fact]
    public async Task ReduceOnProvider_SyncsDepartmentAggregate()
    {
        var (ctx, svc) = await BuildAsync(deptBytes: 10 * GB);
        using var db = ctx.Db;

        await svc.ReduceOnProviderAsync(QuotaOwnerKind.Department, ctx.DeptId, ctx.Gdp1Id, 4 * GB, default);
        db.SaveChanges();

        var dept = db.Departments.Find(ctx.DeptId)!;
        Assert.Equal(6 * GB, dept.QuotaBytes); // 10 − 4
    }
}
