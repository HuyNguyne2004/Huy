using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Triển khai <see cref="IQuotaAllocationService"/>.
/// Không gọi <c>SaveChangesAsync</c>, không mở transaction — caller lo cả hai.
/// </summary>
public sealed class QuotaAllocationService : IQuotaAllocationService
{
    private readonly IApplicationDbContext _db;

    public QuotaAllocationService(IApplicationDbContext db) => _db = db;

    // ── Public API ──────────────────────────────────────────────────────────

    // Caller holds the employee lifecycle fence and owns the transaction.
    public async Task<EmployeeQuotaReclamation> ReclaimEmployeeAsync(Guid userId, Guid departmentId, CancellationToken ct)
    {
        var user = await _db.Users.SingleAsync(u => u.Id == userId, ct);
        if (user.DepartmentId != departmentId) throw new BusinessRuleException("Employee department changed.");
        var rows = await _db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == userId).ToListAsync(ct);
        long previous = 0, retained = 0, returned = 0;
        foreach (var row in rows)
        {
            // Upload cancellation updates counters directly in relational databases.
            var tracked = _db.ChangeTracker.Entries<QuotaAllocation>().Single(e => e.Entity == row);
            if (_db.Database.IsRelational() && tracked.State == EntityState.Unchanged) await tracked.ReloadAsync(ct);
            if (!row.ParentAllocationId.HasValue || row.AllocatedToChildrenBytes != 0 || row.UsedBytes < 0 || row.GrantedBytes < 0)
                throw new BusinessRuleException("Employee quota requires reconciliation before offboarding.");
            var parent = await _db.QuotaAllocations.SingleAsync(a => a.Id == row.ParentAllocationId, ct);
            if (parent.OwnerKind != QuotaOwnerKind.Department || parent.OwnerId != departmentId || parent.TenantId != user.TenantId
                || parent.StorageProviderId != row.StorageProviderId || parent.RootAllocationId != row.RootAllocationId)
                throw new BusinessRuleException("Employee quota has an invalid department parent.");
            previous = checked(previous + row.GrantedBytes);
            var free = Math.Max(0, row.GrantedBytes - row.UsedBytes);
            if (parent.AllocatedToChildrenBytes < row.GrantedBytes) throw new BusinessRuleException("Department allocation counters require reconciliation.");
            row.GrantedBytes -= free;
            parent.AllocatedToChildrenBytes -= free;
            parent.Version++;
            row.Version++;
            retained = checked(retained + row.GrantedBytes);
            returned = checked(returned + free);
        }
        // Preserve charged bytes even when an existing account is over quota.
        // The generic ownership transfer retains the provider/root/file references.
        await TransferOwnerAsync(QuotaOwnerKind.User, userId, QuotaOwnerKind.DepartmentShared, departmentId, ct);
        _db.AuditLogs.Add(new AuditLog { TenantId = user.TenantId, DepartmentId = departmentId,
            Action = "EmployeeQuotaReclaimed", EntityName = "User", EntityId = userId,
            Details = System.Text.Json.JsonSerializer.Serialize(new { PreviousQuotaBytes = previous,
                RetainedQuotaBytes = retained, ReturnedQuotaBytes = returned, AllocationIds = rows.Select(a => a.Id).ToArray() }) });
        return new(previous, retained, returned);
    }

    public async Task<QuotaAllocationChange> GrantAsync(
        QuotaOwnerKind kind, Guid ownerId, long bytes, Guid? storageProviderId, CancellationToken ct)
    {
        if (kind == QuotaOwnerKind.Tenant)
        {
            if (storageProviderId is null)
                throw new BusinessRuleException("Cấp quota cho Tenant phải chọn tài khoản lưu trữ.");
            return await GrantTenantAsync(ownerId, bytes, storageProviderId.Value, ct);
        }

        // storageProviderId: null nghĩa là tự động phân bổ FIFO; có giá trị nghĩa là trích từ StorageProvider cụ thể của cấp cha.
        return await GrantSubAsync(kind, ownerId, bytes, storageProviderId, ct);
    }

    public Task<QuotaAllocationChange> ReduceAsync(
        QuotaOwnerKind kind, Guid ownerId, long bytes, CancellationToken ct)
        => ReduceAsync(kind, ownerId, bytes, null, ct);

    public async Task<QuotaAllocationChange> ReduceAsync(
        QuotaOwnerKind kind, Guid ownerId, long bytes, Guid? storageProviderId, CancellationToken ct)
    {
        // Load tất cả phần của owner này.
        var ownRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);

        long oldTotal = ownRows.Sum(a => a.GrantedBytes);

        var targetRows = ownRows;
        if (storageProviderId.HasValue)
        {
            targetRows = ownRows.Where(a => a.StorageProviderId == storageProviderId.Value).ToList();
            long providerGranted = targetRows.Sum(a => Math.Max(0L, a.GrantedBytes));
            if (bytes > providerGranted)
                throw new BusinessRuleException(
                    $"Tài khoản lưu trữ được chọn chỉ đang có {FormatBytes(providerGranted)}, không đủ để giảm {FormatBytes(bytes)}.");
        }

        // Recheck actual child grants as well as cached counters before taking quota back.
        var capacity = await LoadReductionCapacityAsync(kind, ownerId, ownRows, ct);
        var rootCreatedAts = await LoadRootCreatedAtsAsync(targetRows, ct);
        var candidates = targetRows.Select(a => new AllocationCandidate(
            a.Id,
            rootCreatedAts.GetValueOrDefault(a.RootAllocationId, a.CreatedAt),
            a.CreatedAt,
            capacity.FreeByAllocation[a.Id])).ToList();

        long reducible = Math.Min(candidates.Sum(c => c.AvailableBytes), capacity.Reducible);
        if (bytes > reducible)
        {
            long targetTotal = targetRows.Sum(a => a.GrantedBytes);
            throw new BusinessRuleException(QuotaMessages.ReduceBelowFloor(kind, targetTotal - reducible));
        }

        var slices = QuotaAllocationPlanner.PlanReduce(candidates, bytes);

        var touched = new List<Guid>();
        foreach (var slice in slices)
        {
            var alloc = ownRows.First(a => a.Id == slice.AllocationId);
            alloc.GrantedBytes -= slice.Bytes;
            alloc.Version++;
            touched.Add(alloc.Id);

            if (alloc.ParentAllocationId.HasValue)
            {
                var parent = await _db.QuotaAllocations
                    .FindAsync(new object?[] { alloc.ParentAllocationId.Value }, ct);
                if (parent is not null)
                {
                    parent.AllocatedToChildrenBytes -= slice.Bytes;
                    parent.Version++;
                    touched.Add(parent.Id);
                }
            }
        }

        long newTotal = oldTotal - bytes;
        Guid tenantId = await GetTenantIdAsync(kind, ownerId, ct);
        await SyncAggregateAsync(kind, ownerId, tenantId, newTotal, ct);

        return new QuotaAllocationChange(oldTotal, newTotal, touched.Distinct().ToList());
    }

    public async Task<long> GetReducibleBytesAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        var rows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);
        return (await LoadReductionCapacityAsync(kind, ownerId, rows, ct)).Reducible;
    }

    private async Task<(Dictionary<Guid, long> FreeByAllocation, long Reducible)> LoadReductionCapacityAsync(
        QuotaOwnerKind kind, Guid ownerId, List<QuotaAllocation> rows, CancellationToken ct, bool separateUsedBytes = false)
    {
        var childGrants = new Dictionary<Guid, long>();
        long aggregateFloor = 0;
        if (kind is QuotaOwnerKind.Tenant or QuotaOwnerKind.Department)
        {
            var rootIds = rows.Select(a => a.Id).ToArray();
            var children = await _db.QuotaAllocations.IgnoreQueryFilters()
                .Where(a => a.ParentAllocationId.HasValue && rootIds.Contains(a.ParentAllocationId.Value))
                .ToListAsync(ct);
            // A grant and a reduction can share one unit of work before SaveChanges.
            children.AddRange(_db.QuotaAllocations.Local.Where(a => a.ParentAllocationId.HasValue
                && rootIds.Contains(a.ParentAllocationId.Value) && !children.Contains(a)).ToList());
            childGrants = children.GroupBy(a => a.ParentAllocationId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(a => a.GrantedBytes));
            if (kind == QuotaOwnerKind.Tenant)
            {
                var departmentBudgets = await _db.Departments.IgnoreQueryFilters()
                    .Where(d => d.TenantId == ownerId).SumAsync(d => d.QuotaBytes, ct);
                var used = await _db.Tenants.IgnoreQueryFilters().Where(t => t.Id == ownerId)
                    .Select(t => t.StorageUsedBytes).FirstOrDefaultAsync(ct);
                aggregateFloor = Math.Max(departmentBudgets, used);
            }
            else
            {
                var department = await _db.Departments.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.Id == ownerId, ct);
                var userBudgets = await _db.UserStorageQuotas.IgnoreQueryFilters()
                    .Where(q => q.DepartmentId == ownerId || q.DepartmentId == null && q.User.DepartmentId == ownerId)
                    .SumAsync(q => q.QuotaBytes, ct);
                aggregateFloor = Math.Max(checked(userBudgets + (department?.SharedQuotaBytes ?? 0)), department?.UsedBytes ?? 0);
            }
        }

        var free = rows.ToDictionary(a => a.Id, a => Math.Max(0L, a.GrantedBytes
            - (separateUsedBytes
                ? checked(a.UsedBytes + Math.Max(a.AllocatedToChildrenBytes, childGrants.GetValueOrDefault(a.Id)))
                : Math.Max(a.UsedBytes, Math.Max(a.AllocatedToChildrenBytes, childGrants.GetValueOrDefault(a.Id))))));
        var reducible = free.Values.Sum();
        if (kind is QuotaOwnerKind.Tenant or QuotaOwnerKind.Department)
            reducible = Math.Min(reducible, Math.Max(0L, rows.Sum(a => a.GrantedBytes) - aggregateFloor));
        return (free, reducible);
    }

    public async Task<IReadOnlyDictionary<Guid, long>> GetReducibleByProviderAsync(
        QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        var rows = await _db.QuotaAllocations.Where(a => a.OwnerKind == kind && a.OwnerId == ownerId).ToListAsync(ct);
        rows.AddRange(_db.QuotaAllocations.Local.Where(a => a.OwnerKind == kind && a.OwnerId == ownerId && !rows.Contains(a)).ToList());
        var capacity = await LoadReductionCapacityAsync(kind, ownerId, rows, ct, separateUsedBytes: true);
        return rows.GroupBy(a => a.StorageProviderId).ToDictionary(g => g.Key,
            g => Math.Min(g.Sum(a => capacity.FreeByAllocation[a.Id]), capacity.Reducible));
    }

    public async Task<QuotaAllocationChange> ReduceOnProviderAsync(
        QuotaOwnerKind kind, Guid ownerId, Guid storageProviderId, long bytes, CancellationToken ct)
    {
        // Load tất cả dòng của owner trên provider được chỉ định (DB + Local chưa SaveChanges).
        var allOwnerRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);
        allOwnerRows.AddRange(_db.QuotaAllocations.Local
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId && !allOwnerRows.Contains(a)));

        var providerRows = allOwnerRows.Where(a => a.StorageProviderId == storageProviderId).ToList();
        if (providerRows.Count == 0 && bytes > 0)
            throw new BusinessRuleException($"Phòng ban không có hạn mức trên nguồn lưu trữ được chọn.");

        long oldTotal = allOwnerRows.Sum(a => a.GrantedBytes);

        var capacity = await LoadReductionCapacityAsync(kind, ownerId, allOwnerRows, ct, separateUsedBytes: true);
        var rootCreatedAts = await LoadRootCreatedAtsAsync(providerRows, ct);
        var candidates = providerRows.Select(a => new AllocationCandidate(
            a.Id,
            rootCreatedAts.GetValueOrDefault(a.RootAllocationId, a.CreatedAt),
            a.CreatedAt,
            capacity.FreeByAllocation[a.Id])).ToList();

        var reducible = Math.Min(candidates.Sum(c => c.AvailableBytes), capacity.Reducible);
        if (bytes > reducible)
            throw new BusinessRuleException(QuotaMessages.ReduceBelowFloor(kind, providerRows.Sum(a => a.GrantedBytes) - reducible));

        var slices = QuotaAllocationPlanner.PlanReduce(candidates, bytes);

        var touched = new List<Guid>();
        foreach (var slice in slices)
        {
            var alloc = providerRows.First(a => a.Id == slice.AllocationId);
            alloc.GrantedBytes -= slice.Bytes;
            alloc.Version++;
            touched.Add(alloc.Id);

            if (alloc.ParentAllocationId.HasValue)
            {
                var parent = _db.QuotaAllocations.Local.FirstOrDefault(a => a.Id == alloc.ParentAllocationId.Value)
                    ?? await _db.QuotaAllocations.FindAsync(new object?[] { alloc.ParentAllocationId.Value }, ct);
                if (parent is not null)
                {
                    parent.AllocatedToChildrenBytes -= slice.Bytes;
                    parent.Version++;
                    touched.Add(parent.Id);
                }
            }
        }

        // Tính lại từ toàn bộ dòng (không phải old − bytes) để an toàn khi nhiều lần gọi trong UoW.
        long newTotal = allOwnerRows.Sum(a => a.GrantedBytes);
        Guid tenantId = await GetTenantIdAsync(kind, ownerId, ct);
        await SyncAggregateAsync(kind, ownerId, tenantId, newTotal, ct);

        return new QuotaAllocationChange(oldTotal, newTotal, touched.Distinct().ToList());
    }

    public Task<QuotaAllocationChange> SetTotalAsync(
        QuotaOwnerKind kind, Guid ownerId, long newTotalBytes, CancellationToken ct)
        => SetTotalAsync(kind, ownerId, newTotalBytes, null, ct);

    public async Task<QuotaAllocationChange> SetTotalAsync(
        QuotaOwnerKind kind, Guid ownerId, long newTotalBytes, Guid? storageProviderId, CancellationToken ct)
    {
        if (kind == QuotaOwnerKind.Tenant)
            throw new BusinessRuleException("SetTotalAsync không hỗ trợ cấp Tenant. Dùng GrantAsync hoặc ReduceAsync trực tiếp.");

        var allocations = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);
        long currentTotal = allocations.Sum(a => a.GrantedBytes);

        if (newTotalBytes == currentTotal)
            return new QuotaAllocationChange(currentTotal, currentTotal, Array.Empty<Guid>());

        if (newTotalBytes > currentTotal)
            return await GrantAsync(kind, ownerId, newTotalBytes - currentTotal, storageProviderId, ct);

        return await ReduceAsync(kind, ownerId, currentTotal - newTotalBytes, storageProviderId, ct);
    }

    public async Task<IReadOnlyList<QuotaAllocation>> GetOrderedAsync(
        QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        var allocations = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);

        var rootCreatedAts = await LoadRootCreatedAtsAsync(allocations, ct);

        return allocations
            .OrderBy(a => rootCreatedAts.GetValueOrDefault(a.RootAllocationId, a.CreatedAt))
            .ThenBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .ToList();
    }

    public async Task TransferOwnerAsync(
        QuotaOwnerKind fromKind, Guid fromId, QuotaOwnerKind toKind, Guid toId, CancellationToken ct)
    {
        var sourceRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == fromKind && a.OwnerId == fromId)
            .ToListAsync(ct);

        // Load tất cả phần hiện có của to-owner (để gộp hoặc sử dụng làm danh sách tổng hợp).
        var toRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == toKind && a.OwnerId == toId)
            .ToListAsync(ct);
        toRows.AddRange(_db.QuotaAllocations.Local.Where(a => a.OwnerKind == toKind && a.OwnerId == toId && !toRows.Contains(a)));

        foreach (var src in sourceRows)
        {
            // CRITICAL 4: Match on both StorageProviderId and RootAllocationId to maintain FIFO order
            var existing = toRows.FirstOrDefault(a =>
                a.StorageProviderId == src.StorageProviderId &&
                a.RootAllocationId == src.RootAllocationId);
            if (existing is not null)
            {
                // Gộp: cộng Granted/Allocated/Used vào phần đích.
                existing.GrantedBytes += src.GrantedBytes;
                existing.AllocatedToChildrenBytes += src.AllocatedToChildrenBytes;
                existing.UsedBytes += src.UsedBytes;
                existing.Version++;

                // Trỏ lại FileEntry.QuotaAllocationId cho tất cả file đang dùng phần nguồn.
                var files = await _db.FileEntries
                    .Where(f => f.QuotaAllocationId == src.Id)
                    .ToListAsync(ct);
                foreach (var file in files)
                    file.QuotaAllocationId = existing.Id;

                // Trỏ lại FileChunk.AllocationId trong cùng giao dịch (spec 5.5).
                var chunks = await _db.FileChunks
                    .Where(c => c.AllocationId == src.Id)
                    .ToListAsync(ct);
                foreach (var chunk in chunks)
                    chunk.AllocationId = existing.Id;

                // CRITICAL 4: Re-point child allocations from deleted src to existing dest
                var srcChildAllocs = await _db.QuotaAllocations
                    .Where(a => a.ParentAllocationId == src.Id)
                    .ToListAsync(ct);
                foreach (var child in srcChildAllocs)
                    child.ParentAllocationId = existing.Id;

                _db.QuotaAllocations.Remove(src);
            }
            else
            {
                // Đổi chủ sở hữu; RootAllocationId already points to correct Tenant-level root.
                src.OwnerKind = toKind;
                src.OwnerId = toId;
                src.Version++;
                toRows.Add(src);
            }
        }

        // Đồng bộ from-owner → 0.
        Guid fromTenantId = await GetTenantIdAsync(fromKind, fromId, ct);
        await SyncAggregateAsync(fromKind, fromId, fromTenantId, 0, ct);
        if (fromKind == QuotaOwnerKind.User)
        {
            var fromQuota = _db.UserStorageQuotas.Local.FirstOrDefault(q => q.UserId == fromId)
                ?? await _db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == fromId, ct);
            if (fromQuota is not null)
            {
                fromQuota.QuotaBytes = 0;
                fromQuota.UsedBytes = 0;
            }
        }

        // Đồng bộ to-owner từ danh sách tổng hợp (gồm cả phần vừa chuyển).
        long toNewTotal = toRows.Sum(a => a.GrantedBytes);
        Guid toTenantId = await GetTenantIdAsync(toKind, toId, ct);
        await SyncAggregateAsync(toKind, toId, toTenantId, toNewTotal, ct);

        // Đồng bộ UsedBytes nếu to-owner là DepartmentShared hoặc User.
        if (toKind == QuotaOwnerKind.DepartmentShared)
        {
            long toUsedTotal = toRows.Sum(a => a.UsedBytes);
            var dept = await _db.Departments.FindAsync(new object?[] { toId }, ct);
            if (dept is not null)
                dept.SharedUsedBytes = toUsedTotal;
        }
        else if (toKind == QuotaOwnerKind.User)
        {
            long toUsedTotal = toRows.Sum(a => a.UsedBytes);
            var toQuota = _db.UserStorageQuotas.Local.FirstOrDefault(q => q.UserId == toId)
                ?? await _db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == toId, ct);
            if (toQuota is null)
            {
                var toUser = _db.Users.Local.FirstOrDefault(u => u.Id == toId)
                    ?? await _db.Users.FindAsync(new object?[] { toId }, ct);
                toQuota = new UserStorageQuota
                {
                    Id = Guid.NewGuid(),
                    UserId = toId,
                    DepartmentId = toUser?.DepartmentId,
                    QuotaBytes = 0,
                    UsedBytes = 0
                };
                _db.UserStorageQuotas.Add(toQuota);
            }
            toQuota.UsedBytes = toUsedTotal;
        }
    }

    public async Task<long> MoveFileQuotaAsync(
        QuotaOwnerKind fromKind, Guid fromId,
        QuotaOwnerKind toKind, Guid toId,
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken ct)
    {
        if (fileIds.Count == 0) return 0L;

        // Load các file có QuotaAllocationId trong danh sách.
        var files = await _db.FileEntries
            .Where(f => fileIds.Contains(f.Id) && f.QuotaAllocationId.HasValue)
            .ToListAsync(ct);

        if (files.Count == 0) return 0L;

        // Nhóm theo phần nguồn.
        var allocIds = files.Select(f => f.QuotaAllocationId!.Value).Distinct().ToList();
        var srcAllocations = await _db.QuotaAllocations
            .Where(a => allocIds.Contains(a.Id) && a.OwnerKind == fromKind && a.OwnerId == fromId)
            .ToListAsync(ct);

        long totalMoved = 0L;

        foreach (var src in srcAllocations)
        {
            var srcFiles = files.Where(f => f.QuotaAllocationId == src.Id).ToList();
            long b = srcFiles.Sum(f => f.SizeBytes);

            if (b > src.UsedBytes || b > src.GrantedBytes)
                throw new BusinessRuleException(HandoverMessages.QuotaInconsistent);

            // Tìm phần đích cùng (StorageProviderId, RootAllocationId).
            var dest = await _db.QuotaAllocations.FirstOrDefaultAsync(a =>
                a.OwnerKind == toKind && a.OwnerId == toId &&
                a.StorageProviderId == src.StorageProviderId &&
                a.RootAllocationId == src.RootAllocationId, ct);

            if (dest is null)
            {
                dest = new QuotaAllocation
                {
                    Id = Guid.NewGuid(),
                    TenantId = src.TenantId,
                    OwnerKind = toKind,
                    OwnerId = toId,
                    StorageProviderId = src.StorageProviderId,
                    ParentAllocationId = src.ParentAllocationId,
                    RootAllocationId = src.RootAllocationId,
                    GrantedBytes = 0,
                    AllocatedToChildrenBytes = 0,
                    UsedBytes = 0,
                    Version = 0
                };
                _db.QuotaAllocations.Add(dest);
            }

            src.GrantedBytes -= b;
            src.UsedBytes -= b;
            src.Version++;

            dest.GrantedBytes += b;
            dest.UsedBytes += b;
            dest.Version++;

            foreach (var f in srcFiles)
            {
                f.QuotaAllocationId = dest.Id;
                // I6: repoint FileChunk rows on this allocation to the new owner's allocation.
                var currentVersion = await _db.FileContentVersions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(v => v.FileId == f.Id && v.DocumentVersion == f.DocumentVersion, ct);
                if (currentVersion != null)
                {
                    var chunksToMove = await _db.FileChunks.IgnoreQueryFilters()
                        .Where(c => c.FileContentVersionId == currentVersion.Id && c.AllocationId == src.Id)
                        .ToListAsync(ct);
                    foreach (var chunk in chunksToMove)
                        chunk.AllocationId = dest.Id;
                }
            }

            totalMoved += b;
        }

        if (totalMoved == 0) return 0L;

        // Đồng bộ aggregate của from-owner.
        await SyncAggregateWithUsedAsync(fromKind, fromId, ct);

        // Đồng bộ aggregate của to-owner.
        await SyncAggregateWithUsedAsync(toKind, toId, ct);

        return totalMoved;
    }

    /// <summary>
    /// Đồng bộ cả QuotaBytes và UsedBytes của aggregate tương ứng với owner từ các dòng QuotaAllocation trong DB/Local.
    /// </summary>
    private async Task SyncAggregateWithUsedAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        // Tính từ local + DB (kết hợp cả hai để tránh mất dữ liệu chưa SaveChanges).
        var dbRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);
        var localRows = _db.QuotaAllocations.Local
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId && !dbRows.Contains(a))
            .ToList();
        var allRows = dbRows.Concat(localRows).ToList();

        long totalGranted = allRows.Sum(a => a.GrantedBytes);
        long totalUsed = allRows.Sum(a => a.UsedBytes);

        switch (kind)
        {
            case QuotaOwnerKind.User:
                {
                    var quota = _db.UserStorageQuotas.Local.FirstOrDefault(q => q.UserId == ownerId)
                        ?? await _db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == ownerId, ct);
                    if (quota is null)
                    {
                        var user = _db.Users.Local.FirstOrDefault(u => u.Id == ownerId)
                            ?? await _db.Users.FindAsync(new object?[] { ownerId }, ct);
                        quota = new UserStorageQuota
                        {
                            Id = Guid.NewGuid(),
                            UserId = ownerId,
                            DepartmentId = user?.DepartmentId,
                            QuotaBytes = 0,
                            UsedBytes = 0
                        };
                        _db.UserStorageQuotas.Add(quota);
                    }
                    quota.QuotaBytes = totalGranted;
                    quota.UsedBytes = totalUsed;
                    break;
                }
            case QuotaOwnerKind.DepartmentShared:
                {
                    var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct);
                    if (dept is not null)
                    {
                        dept.SharedQuotaBytes = totalGranted;
                        dept.SharedUsedBytes = totalUsed;
                    }
                    break;
                }
            case QuotaOwnerKind.Department:
                {
                    var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct);
                    if (dept is not null) dept.QuotaBytes = totalGranted;
                    break;
                }
            case QuotaOwnerKind.Tenant:
                {
                    var tenant = await _db.Tenants.FindAsync(new object?[] { ownerId }, ct);
                    if (tenant is not null) tenant.StorageQuotaBytes = totalGranted;
                    break;
                }
        }
    }

    // ── Private helpers ─────────────────────────────────────────────────────

    private async Task<QuotaAllocationChange> GrantTenantAsync(
        Guid tenantId, long bytes, Guid storageProviderId, CancellationToken ct)
    {
        var provider = await _db.StorageProviders.FindAsync(new object?[] { storageProviderId }, ct);
        if (provider is null || !provider.IsActive)
            throw new BusinessRuleException("Tài khoản lưu trữ không tồn tại hoặc đã bị vô hiệu hoá.");

        // grantedToTenants: tổng trên TOÀN tài khoản (trước khi cấp lần này).
        long grantedToTenants = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == storageProviderId)
            .SumAsync(a => a.GrantedBytes, ct);

        long available = ProviderCapacity.AvailableForGrant(provider, grantedToTenants);
        if (bytes > available)
            throw new BusinessRuleException($"Tài khoản lưu trữ chỉ còn {available} để cấp.");

        // Load phần của tenant này trên tài khoản (để tính old total và tìm/tạo dòng).
        var tenantRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId)
            .ToListAsync(ct);
        // Thêm các dòng vừa tạo trong cùng unit of work (chưa SaveChanges).
        tenantRows.AddRange(_db.QuotaAllocations.Local
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId && !tenantRows.Contains(a))
            .ToList());
        long oldTotal = tenantRows.Sum(a => a.GrantedBytes);

        var row = tenantRows.FirstOrDefault(a => a.StorageProviderId == storageProviderId);
        if (row is null)
        {
            var newId = Guid.NewGuid();
            row = new QuotaAllocation
            {
                Id = newId,
                TenantId = tenantId,
                OwnerKind = QuotaOwnerKind.Tenant,
                OwnerId = tenantId,
                StorageProviderId = storageProviderId,
                ParentAllocationId = null,
                RootAllocationId = newId, // phân bổ gốc tự tham chiếu
                GrantedBytes = 0,
                AllocatedToChildrenBytes = 0,
                UsedBytes = 0,
                Version = 0
            };
            _db.QuotaAllocations.Add(row);
            tenantRows.Add(row);
        }

        row.GrantedBytes += bytes;
        row.Version++;

        // Đồng bộ Tenant.StorageQuotaBytes.
        long newTotal = oldTotal + bytes;
        var tenant = await _db.Tenants.FindAsync(new object?[] { tenantId }, ct);
        if (tenant is not null)
            tenant.StorageQuotaBytes = newTotal;

        return new QuotaAllocationChange(oldTotal, newTotal, new[] { row.Id });
    }

    private async Task<QuotaAllocationChange> GrantSubAsync(
        QuotaOwnerKind kind, Guid ownerId, long bytes, Guid? storageProviderId, CancellationToken ct)
    {
        var (parentKind, parentOwnerId, tenantId) = await ResolveParentAsync(kind, ownerId, ct);

        // Load phần của cấp cha.
        var parentRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == parentKind && a.OwnerId == parentOwnerId)
            .ToListAsync(ct);

        // Phần cha vừa được thêm trong cùng unit of work (chưa SaveChanges) không có trong kết quả query,
        // ví dụ duyệt yêu cầu: bù quota cho Tenant trên tài khoản lưu trữ mới rồi cấp ngay cho phòng ban.
        parentRows.AddRange(_db.QuotaAllocations.Local
            .Where(a => a.OwnerKind == parentKind && a.OwnerId == parentOwnerId && !parentRows.Contains(a))
            .ToList());

        // Nếu chỉ định StorageProviderId: lọc nguồn của cấp cha theo đúng provider đó
        if (storageProviderId.HasValue)
        {
            parentRows = parentRows.Where(a => a.StorageProviderId == storageProviderId.Value).ToList();
            if (parentRows.Count == 0)
            {
                throw new BusinessRuleException("Tài khoản lưu trữ được chọn không có hạn mức khả dụng ở cấp quản lý trực tiếp.");
            }
        }

        // Tra cứu CreatedAt của root allocation để sắp FIFO.
        var rootCreatedAts = await LoadRootCreatedAtsAsync(parentRows, ct);

        // AvailableBytes = GrantedBytes - AllocatedToChildrenBytes của phần cha.
        var candidates = parentRows.Select(a => new AllocationCandidate(
            a.Id,
            rootCreatedAts.GetValueOrDefault(a.RootAllocationId, a.CreatedAt),
            a.CreatedAt,
            a.GrantedBytes - a.AllocatedToChildrenBytes)).ToList();

        //Tổng số dung lượng còn lại
        long availableInCandidates = candidates.Sum(c => Math.Max(0L, c.AvailableBytes));
        if (availableInCandidates < bytes)
        {
            if (storageProviderId.HasValue)
            {
                throw new BusinessRuleException($"Tài khoản lưu trữ được chọn không đủ dung lượng khả dụng (Yêu cầu: {FormatBytes(bytes)}, Khả dụng còn: {FormatBytes(availableInCandidates)}).");
            }
            throw new BusinessRuleException("Cấp trên không còn đủ hạn mức để cấp thêm.");
        }

        var slices = QuotaAllocationPlanner.PlanSplit(candidates, bytes);

        // Load phần hiện có của owner cấp con.
        var childRows = await _db.QuotaAllocations
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);
        // Thêm các dòng vừa tạo trong cùng unit of work (chưa SaveChanges) để tính tổng đúng
        // khi nhiều lần GrantAsync chạy liên tiếp mà chưa SaveChanges ở giữa.
        childRows.AddRange(_db.QuotaAllocations.Local
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId && !childRows.Contains(a))
            .ToList());
        long oldTotal = childRows.Sum(a => a.GrantedBytes);

        var touched = new List<Guid>();
        foreach (var slice in slices)
        {
            var parent = parentRows.First(a => a.Id == slice.AllocationId);

            // Tìm hoặc tạo phần con tương ứng với phần cha này.
            var child = childRows.FirstOrDefault(a => a.ParentAllocationId == slice.AllocationId);
            if (child is null)
            {
                child = new QuotaAllocation
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    OwnerKind = kind,
                    OwnerId = ownerId,
                    StorageProviderId = parent.StorageProviderId,
                    ParentAllocationId = parent.Id,
                    RootAllocationId = parent.RootAllocationId,
                    GrantedBytes = 0,
                    AllocatedToChildrenBytes = 0,
                    UsedBytes = 0,
                    Version = 0
                };
                _db.QuotaAllocations.Add(child);
                childRows.Add(child);
            }

            child.GrantedBytes += slice.Bytes;
            child.Version++;
            touched.Add(child.Id);

            parent.AllocatedToChildrenBytes += slice.Bytes;
            parent.Version++;
            touched.Add(parent.Id);
        }

        long newTotal = childRows.Sum(a => a.GrantedBytes);
        await SyncAggregateAsync(kind, ownerId, tenantId, newTotal, ct);

        return new QuotaAllocationChange(oldTotal, newTotal, touched.Distinct().ToList());
    }

    /// <summary>
    /// Xác định cấp cha và TenantId của một owner cấp con.
    /// </summary>
    private async Task<(QuotaOwnerKind parentKind, Guid parentOwnerId, Guid tenantId)> ResolveParentAsync(
        QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        switch (kind)
        {
            case QuotaOwnerKind.Department:
                {
                    var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct)
                        ?? throw new BusinessRuleException("Phòng ban không tồn tại.");
                    return (QuotaOwnerKind.Tenant, dept.TenantId, dept.TenantId);
                }
            case QuotaOwnerKind.User:
                {
                    var user = await _db.Users.FindAsync(new object?[] { ownerId }, ct)
                        ?? throw new BusinessRuleException("Người dùng không tồn tại.");
                    if (user.DepartmentId is null)
                        throw new BusinessRuleException("Người dùng không thuộc phòng ban nào.");
                    return (QuotaOwnerKind.Department, user.DepartmentId.Value, user.TenantId!.Value);
                }
            case QuotaOwnerKind.DepartmentShared:
                {
                    var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct)
                        ?? throw new BusinessRuleException("Phòng ban không tồn tại.");
                    return (QuotaOwnerKind.Department, ownerId, dept.TenantId);
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    /// <summary>
    /// Đồng bộ trường tổng hạn mức trên entity tương ứng với owner.
    /// </summary>
    private async Task SyncAggregateAsync(
        QuotaOwnerKind kind, Guid ownerId, Guid tenantId, long newTotal, CancellationToken ct)
    {
        switch (kind)
        {
            case QuotaOwnerKind.Tenant:
                {
                    var tenant = await _db.Tenants.FindAsync(new object?[] { ownerId }, ct);
                    if (tenant is not null) tenant.StorageQuotaBytes = newTotal;
                    break;
                }
            case QuotaOwnerKind.Department:
                {
                    var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct);
                    if (dept is not null) dept.QuotaBytes = newTotal;
                    break;
                }
            case QuotaOwnerKind.User:
                {
                    var quota = _db.UserStorageQuotas.Local.FirstOrDefault(q => q.UserId == ownerId)
                        ?? await _db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == ownerId, ct);

                    if (quota is null)
                    {
                        var user = _db.Users.Local.FirstOrDefault(u => u.Id == ownerId)
                            ?? await _db.Users.FindAsync(new object?[] { ownerId }, ct);
                        quota = new UserStorageQuota
                        {
                            Id = Guid.NewGuid(),
                            UserId = ownerId,
                            DepartmentId = user?.DepartmentId,
                            QuotaBytes = 0,
                            UsedBytes = 0
                        };
                        _db.UserStorageQuotas.Add(quota);
                    }
                    quota.QuotaBytes = newTotal;
                    break;
                }
            case QuotaOwnerKind.DepartmentShared:
                {
                    var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct);
                    if (dept is not null) dept.SharedQuotaBytes = newTotal;
                    break;
                }
        }
    }

    /// <summary>
    /// Tra cứu <c>CreatedAt</c> của root allocation cho danh sách phần đã load.
    /// Nếu root == bản thân (Tenant-level), dùng trực tiếp CreatedAt của phần đó.
    /// </summary>
    private async Task<Dictionary<Guid, DateTime>> LoadRootCreatedAtsAsync(
        IEnumerable<QuotaAllocation> rows, CancellationToken ct)
    {
        var list = rows.ToList();
        if (list.Count == 0) return new Dictionary<Guid, DateTime>();

        var rootIds = list.Select(a => a.RootAllocationId).Distinct().ToList();

        // Những phần là root (RootAllocationId == Id) đã có CreatedAt trong list.
        var selfRoot = list.Where(a => a.RootAllocationId == a.Id)
            .ToDictionary(a => a.Id, a => a.CreatedAt);

        var missingIds = rootIds.Where(id => !selfRoot.ContainsKey(id)).ToList();
        if (missingIds.Count == 0) return selfRoot;

        var fromDb = await _db.QuotaAllocations
            .Where(a => missingIds.Contains(a.Id))
            .Select(a => new { a.Id, a.CreatedAt })
            .ToListAsync(ct);

        foreach (var r in fromDb)
            selfRoot[r.Id] = r.CreatedAt;

        return selfRoot;
    }

    /// <summary>Lấy TenantId của một owner theo kind.</summary>
    private async Task<Guid> GetTenantIdAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        if (kind == QuotaOwnerKind.Tenant) return ownerId;
        if (kind is QuotaOwnerKind.Department or QuotaOwnerKind.DepartmentShared)
        {
            var dept = await _db.Departments.FindAsync(new object?[] { ownerId }, ct);
            return dept?.TenantId ?? Guid.Empty;
        }
        if (kind == QuotaOwnerKind.User)
        {
            var user = await _db.Users.FindAsync(new object?[] { ownerId }, ct);
            return user?.TenantId ?? Guid.Empty;
        }
        return Guid.Empty;
    }
}
