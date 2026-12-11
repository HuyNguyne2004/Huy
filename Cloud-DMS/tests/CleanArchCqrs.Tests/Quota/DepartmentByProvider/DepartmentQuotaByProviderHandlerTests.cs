using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AdjustDepartmentQuotaByProvider;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentQuotaAllocations;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace CleanArchCqrs.Tests.Quota.DepartmentByProvider;

/// <summary>
/// Test cho GetDepartmentQuotaAllocationsQueryHandler và AdjustDepartmentQuotaByProviderCommandHandler.
/// Dùng EF InMemory + real QuotaAllocationService.
/// </summary>
public sealed class DepartmentQuotaByProviderHandlerTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public async Task QueryAndAdjustment_ProtectActualEmployeeAndSharedGrants_WhenCachedCounterIsZero()
    {
        var ctx = await BuildAsync(deptBytes: 10 * GB);
        using var db = ctx.Db;
        var employee = new User(ctx.TenantId, ctx.DeptId, "employee@example.test", "Nguyễn", "Văn An", null);
        db.Users.Add(employee); await db.SaveChangesAsync();
        var svc = new QuotaAllocationService(db);
        await svc.GrantAsync(QuotaOwnerKind.User, employee.Id, 3 * GB, null, default);
        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, ctx.DeptId, 2 * GB, null, default);
        await db.SaveChangesAsync();
        var row = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == QuotaOwnerKind.Department);
        row.AllocatedToChildrenBytes = 0; await db.SaveChangesAsync();

        var query = await QueryHandler(ctx).Handle(new(ctx.TenantId, ctx.DeptId), default);
        Assert.True(query.IsSuccess);
        Assert.Equal(5 * GB, query.Value!.MinimumTotalQuotaBytes);
        Assert.Equal(5 * GB, query.Value.Items.Single(i => i.StorageProviderId == ctx.Gdp1Id).MinTargetBytes);
        var request = new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
            new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 10 * GB, 2 * GB) });
        var result = await CommandHandler(ctx).Handle(request, default);
        Assert.True(result.IsFailure);
        Assert.Equal(10 * GB, row.GrantedBytes);
        Assert.Empty(db.AuditLogs);
    }

    private static readonly DateTime Gdp1Time = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Gdp2Time = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    // ── Seed ──────────────────────────────────────────────────────────────────

    private sealed class Ctx
    {
        public Infrastructure.Persistence.AppDbContext Db { get; init; } = null!;
        public Guid TenantId   { get; init; }
        public Guid DeptId     { get; init; }
        public Guid Gdp1Id     { get; init; }
        public Guid Gdp2Id     { get; init; }
        public Guid TenantAdminId { get; init; }
    }

    private static async Task<Ctx> BuildAsync(
        long gdp1TenantGranted = 10 * GB,
        long gdp2TenantGranted = 10 * GB,
        long deptBytes         = 0)
    {
        var db        = TestDbContextFactory.Create();
        var tenantId  = Guid.NewGuid();
        var deptId    = Guid.NewGuid();
        var gdp1Id    = Guid.NewGuid();
        var gdp2Id    = Guid.NewGuid();
        var adminId   = Guid.NewGuid();

        db.StorageProviders.AddRange(
            new StorageProvider { Id = gdp1Id, Name = "GDP1", TotalCapacityBytes = 20 * GB, IsActive = true, CreatedAt = Gdp1Time, ConfigEncrypted = string.Empty, Type = StorageProviderType.GoogleDrive },
            new StorageProvider { Id = gdp2Id, Name = "GDP2", TotalCapacityBytes = 20 * GB, IsActive = true, CreatedAt = Gdp2Time, ConfigEncrypted = string.Empty, Type = StorageProviderType.GoogleDrive });

        db.Tenants.Add(new Tenant(tenantId, "T", "T", 0));
        db.Departments.Add(new Department(deptId, tenantId, "D1", "D1"));

        var t1 = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = gdp1Id, GrantedBytes = gdp1TenantGranted, CreatedAt = Gdp1Time
        };
        t1.RootAllocationId = t1.Id;
        var t2 = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = gdp2Id, GrantedBytes = gdp2TenantGranted, CreatedAt = Gdp2Time
        };
        t2.RootAllocationId = t2.Id;

        db.QuotaAllocations.AddRange(t1, t2);
        db.SaveChanges();

        if (deptBytes > 0)
        {
            var svc = new QuotaAllocationService(db);
            await svc.GrantAsync(QuotaOwnerKind.Department, deptId, deptBytes, null, default);
            db.SaveChanges();
        }

        return new Ctx { Db = db, TenantId = tenantId, DeptId = deptId, Gdp1Id = gdp1Id, Gdp2Id = gdp2Id, TenantAdminId = adminId };
    }

    private static Mock<ICurrentUserService> TenantAdminSvc(Ctx ctx)
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(x => x.Role).Returns("TenantAdmin");
        m.Setup(x => x.TenantId).Returns(ctx.TenantId);
        m.Setup(x => x.UserId).Returns(ctx.TenantAdminId);
        return m;
    }

    private static GetDepartmentQuotaAllocationsQueryHandler QueryHandler(Ctx ctx, Mock<ICurrentUserService>? svc = null)
        => new(ctx.Db, (svc ?? TenantAdminSvc(ctx)).Object, new QuotaAllocationService(ctx.Db));

    private static AdjustDepartmentQuotaByProviderCommandHandler CommandHandler(
        Ctx ctx, Mock<ICurrentUserService>? svc = null,
        ISender? sender = null, IQuotaLockMonitor? lockMon = null)
    {
        var realSvc  = new QuotaAllocationService(ctx.Db);
        var mockLock = lockMon ?? Mock.Of<IQuotaLockMonitor>();
        sender ??= BuildSender(ctx, svc ?? TenantAdminSvc(ctx));
        return new AdjustDepartmentQuotaByProviderCommandHandler(
            ctx.Db, (svc ?? TenantAdminSvc(ctx)).Object,
            realSvc, mockLock, sender, null, null);
    }

    /// <summary>
    /// Xây ISender thực bằng cách wire handler query inline (không dùng DI container).
    /// </summary>
    private static ISender BuildSender(Ctx ctx, Mock<ICurrentUserService> userSvc)
    {
        var mock = new Mock<ISender>();
        mock.Setup(s => s.Send(It.IsAny<GetDepartmentQuotaAllocationsQuery>(), It.IsAny<CancellationToken>()))
            .Returns<GetDepartmentQuotaAllocationsQuery, CancellationToken>(async (q, ct) =>
            {
                var h = new GetDepartmentQuotaAllocationsQueryHandler(ctx.Db, userSvc.Object, new QuotaAllocationService(ctx.Db));
                return await h.Handle(q, ct);
            });
        return mock.Object;
    }

    // ── Query tests ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Query_ReturnsItemsForBothProviders_WhenDeptHasBoth()
    {
        // 12 GB FIFO: GDP1 (10 GB) + GDP2 (2 GB)
        var ctx = await BuildAsync(deptBytes: 12 * GB);
        using var db = ctx.Db;

        var result = await QueryHandler(ctx).Handle(
            new GetDepartmentQuotaAllocationsQuery(ctx.TenantId, ctx.DeptId), default);

        Assert.True(result.IsSuccess);
        var dto = result.Value!;
        Assert.Equal(12 * GB, dto.TotalGrantedBytes);
        Assert.Equal(2, dto.Items.Count);

        var gdp1 = dto.Items.First(i => i.StorageProviderId == ctx.Gdp1Id);
        var gdp2 = dto.Items.First(i => i.StorageProviderId == ctx.Gdp2Id);
        Assert.Equal(10 * GB, gdp1.GrantedBytes);
        Assert.Equal(2 * GB,  gdp2.GrantedBytes);
        // GDP1 đứng trước (FIFO)
        Assert.True(dto.Items.IndexOf(gdp1) < dto.Items.IndexOf(gdp2));
    }

    [Fact]
    public async Task Query_IncludesProviderWithTenantFreeEvenIfDeptHasNone()
    {
        // Phòng ban chỉ có 5 GB trên GDP1; GDP2 tenant còn trống 10 GB mà phòng chưa có phần nào.
        var ctx = await BuildAsync(gdp1TenantGranted: 10 * GB, gdp2TenantGranted: 10 * GB, deptBytes: 5 * GB);
        using var db = ctx.Db;

        var result = await QueryHandler(ctx).Handle(
            new GetDepartmentQuotaAllocationsQuery(ctx.TenantId, ctx.DeptId), default);

        Assert.True(result.IsSuccess);
        var dto = result.Value!;
        Assert.Equal(2, dto.Items.Count); // GDP2 vẫn được trả với grantedBytes = 0

        var gdp2 = dto.Items.First(i => i.StorageProviderId == ctx.Gdp2Id);
        Assert.Equal(0, gdp2.GrantedBytes);
        Assert.Equal(10 * GB, gdp2.TenantFreeBytes);
    }

    [Fact]
    public async Task Query_TotalEqualsDeptStorageQuotaBytes()
    {
        var ctx = await BuildAsync(deptBytes: 7 * GB);
        using var db = ctx.Db;

        var result = await QueryHandler(ctx).Handle(
            new GetDepartmentQuotaAllocationsQuery(ctx.TenantId, ctx.DeptId), default);

        Assert.True(result.IsSuccess);
        var dept = db.Departments.Find(ctx.DeptId)!;
        Assert.Equal(dept.QuotaBytes, result.Value!.TotalGrantedBytes);
    }

    [Fact]
    public async Task Query_Rejected_ForSystemAdmin()
    {
        var ctx = await BuildAsync();
        using var db = ctx.Db;

        var svcMock = new Mock<ICurrentUserService>();
        svcMock.Setup(x => x.Role).Returns("SystemAdmin");
        svcMock.Setup(x => x.TenantId).Returns(ctx.TenantId);

        var result = await QueryHandler(ctx, svcMock).Handle(
            new GetDepartmentQuotaAllocationsQuery(ctx.TenantId, ctx.DeptId), default);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Query_Rejected_ForOtherTenantAdmin()
    {
        var ctx = await BuildAsync();
        using var db = ctx.Db;

        var svcMock = new Mock<ICurrentUserService>();
        svcMock.Setup(x => x.Role).Returns("TenantAdmin");
        svcMock.Setup(x => x.TenantId).Returns(Guid.NewGuid()); // tenant khác

        var result = await QueryHandler(ctx, svcMock).Handle(
            new GetDepartmentQuotaAllocationsQuery(ctx.TenantId, ctx.DeptId), default);

        Assert.False(result.IsSuccess);
    }

    // ── Command tests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Command_GrantOnSingleProvider_OnlyAffectsThatProvider()
    {
        // 5 GB trên GDP1; tăng lên 8 GB
        var ctx = await BuildAsync(deptBytes: 5 * GB);
        using var db = ctx.Db;

        long gdp2Before = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp2Id)
            .Sum(a => a.GrantedBytes);

        var result = await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 5 * GB, 8 * GB) }),
            default);

        Assert.True(result.IsSuccess);
        var gdp1After = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id)
            .Sum(a => a.GrantedBytes);
        var gdp2After = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp2Id)
            .Sum(a => a.GrantedBytes);

        Assert.Equal(8 * GB, gdp1After);
        Assert.Equal(gdp2Before, gdp2After); // GDP2 không đổi
    }

    [Fact]
    public async Task Command_MoveQuotaBetweenProviders_TotalUnchanged()
    {
        // 12 GB FIFO: GDP1 (10 GB) + GDP2 (2 GB).
        // Giảm GDP1 từ 10 → 8 (freed 2 GB), tăng GDP2 từ 2 → 4.
        // Tenant GDP1 free trở lại 2 GB (nhờ reduce trước), tenant GDP2 còn 8 GB free.
        var ctx = await BuildAsync(deptBytes: 12 * GB);
        using var db = ctx.Db;

        var result = await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId, new[]
            {
                new ProviderQuotaTarget(ctx.Gdp1Id, 10 * GB, 8 * GB), // giảm 2 GB
                new ProviderQuotaTarget(ctx.Gdp2Id, 2 * GB, 4 * GB),  // tăng 2 GB
            }),
            default);

        Assert.True(result.IsSuccess, result.Error);
        var dept = db.Departments.Find(ctx.DeptId)!;
        Assert.Equal(12 * GB, dept.QuotaBytes); // tổng không đổi

        var gdp1 = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id)
            .Sum(a => a.GrantedBytes);
        var gdp2 = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp2Id)
            .Sum(a => a.GrantedBytes);
        Assert.Equal(8 * GB, gdp1);
        Assert.Equal(4 * GB, gdp2);
    }

    [Fact]
    public async Task Command_Rejected_WhenBelowMinTarget()
    {
        var ctx = await BuildAsync(deptBytes: 10 * GB);
        using var db = ctx.Db;

        // Giả lập 7 GB đã chia cho thành viên
        var deptRow = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        deptRow.AllocatedToChildrenBytes = 7 * GB;
        db.SaveChanges();

        // reducible = 10 − 7 = 3 GB → target 2 GB phải fail
        var result = await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 10 * GB, 2 * GB) }),
            default);

        Assert.False(result.IsSuccess);
        Assert.Contains("chia cho thành viên", result.Error);

        // Không có gì thay đổi
        var after = db.QuotaAllocations.First(a => a.OwnerKind == QuotaOwnerKind.Department);
        Assert.Equal(10 * GB, after.GrantedBytes);
        Assert.Equal(7 * GB, after.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task Command_Rejected_WhenAboveMaxTarget()
    {
        var ctx = await BuildAsync(gdp2TenantGranted: 2 * GB, deptBytes: 0);
        using var db = ctx.Db;

        // Tenant GDP2 chỉ có 2 GB; thử cấp 5 GB cho phòng ban
        var result = await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp2Id, 0, 5 * GB) }),
            default);

        Assert.False(result.IsSuccess);
        Assert.Contains("chỉ còn trống", result.Error);
    }

    [Fact]
    public async Task Command_AllOrNothing_NothingAppliedWhenOneItemFails()
    {
        // 12 GB: GDP1 (10) + GDP2 (2). Item GDP1 hợp lệ, GDP2 vượt max → cả hai phải rollback.
        var ctx = await BuildAsync(deptBytes: 12 * GB);
        using var db = ctx.Db;

        var gdp1Before = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id)
            .Sum(a => a.GrantedBytes);

        var result = await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId, new[]
            {
                new ProviderQuotaTarget(ctx.Gdp1Id, 10 * GB, 9 * GB),   // hợp lệ (giảm)
                new ProviderQuotaTarget(ctx.Gdp2Id, 2 * GB, 100 * GB),  // vượt max → fail
            }),
            default);

        Assert.False(result.IsSuccess);
        // GDP1 phải vẫn là giá trị cũ (rollback)
        var gdp1After = db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.StorageProviderId == ctx.Gdp1Id)
            .Sum(a => a.GrantedBytes);
        Assert.Equal(gdp1Before, gdp1After);
    }

    [Fact]
    public async Task Command_Rejected_WhenExpectedGrantedBytesConflict()
    {
        var ctx = await BuildAsync(deptBytes: 5 * GB);
        using var db = ctx.Db;

        // Truyền expectedGrantedBytes sai (9 GB thay vì 5 GB thực tế)
        var result = await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 9 * GB /* sai */, 7 * GB) }),
            default);

        Assert.False(result.IsSuccess);
        Assert.Contains("đã thay đổi", result.Error);
    }

    [Fact]
    public async Task Command_Rejected_ForSystemAdmin()
    {
        var ctx = await BuildAsync();
        using var db = ctx.Db;

        var svcMock = new Mock<ICurrentUserService>();
        svcMock.Setup(x => x.Role).Returns("SystemAdmin");
        svcMock.Setup(x => x.TenantId).Returns(ctx.TenantId);

        var result = await CommandHandler(ctx, svcMock).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 0, 1 * GB) }),
            default);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Command_Rejected_ForOtherTenantAdmin()
    {
        var ctx = await BuildAsync();
        using var db = ctx.Db;

        var svcMock = new Mock<ICurrentUserService>();
        svcMock.Setup(x => x.Role).Returns("TenantAdmin");
        svcMock.Setup(x => x.TenantId).Returns(Guid.NewGuid()); // tenant khác

        var result = await CommandHandler(ctx, svcMock).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 0, 1 * GB) }),
            default);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Command_WritesAuditLog_OnSuccess()
    {
        var ctx = await BuildAsync(deptBytes: 5 * GB);
        using var db = ctx.Db;

        await CommandHandler(ctx).Handle(
            new AdjustDepartmentQuotaByProviderCommand(ctx.TenantId, ctx.DeptId,
                new[] { new ProviderQuotaTarget(ctx.Gdp1Id, 5 * GB, 7 * GB) }),
            default);

        var log = db.AuditLogs.FirstOrDefault(l => l.Action == "AdjustDepartmentQuotaByProvider");
        Assert.NotNull(log);
        Assert.Equal(ctx.DeptId, log.EntityId);
    }
}
