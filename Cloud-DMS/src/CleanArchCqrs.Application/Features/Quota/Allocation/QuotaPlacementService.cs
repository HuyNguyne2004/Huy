using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Triển khai <see cref="IQuotaPlacementService"/>.
/// </summary>
public sealed class QuotaPlacementService(
    IApplicationDbContext db,
    UploadQuota? uploadQuota = null,
    IChunkPlacementPlanner? chunkPlanner = null,
    IStorageProviderAlertMonitor? alertMonitor = null) : IQuotaPlacementService
{
    private readonly IChunkPlacementPlanner _planner = chunkPlanner ?? new ChunkPlacementPlanner();

    public async Task<ChunkPlan> PickAsync(DriveRef drive, long sizeBytes, CancellationToken ct)
    {
        // 1. Check IsLocked at all 3 levels first (used >= quota).
        if (await IsUploadLockedAsync(drive, ct))
            throw new UploadQuotaExceededException(QuotaMessages.Locked);

        // 2. Check size-aware: used + size > quota at any level.
        if (await IsExceedingWithSizeAsync(drive, sizeBytes, ct))
            throw new UploadQuotaExceededException(QuotaMessages.Locked);

        // 3. Build LeafAllocationInfo list for all leaf allocations.
        var (ownerKind, ownerId) = drive.Kind == DriveKind.Personal
            ? (QuotaOwnerKind.User, drive.OwnerId)
            : (QuotaOwnerKind.DepartmentShared, drive.OwnerId);

        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        if (leafAllocs.Count == 0)
            throw new UploadQuotaExceededException(QuotaMessages.NoPart);

        // For each leaf, compute ChainFreeBytes = min(Granted - Used) over leaf + ancestors.
        var leafInfos = new List<LeafAllocationInfo>();
        foreach (var leaf in leafAllocs)
        {
            var chainFree = await ComputeChainFreeBytesAsync(leaf, ct);
            long realFree = leaf.StorageProvider is not null
                ? ProviderCapacity.RealFreeBytes(leaf.StorageProvider)
                : 0L;
            bool providerActive = leaf.StorageProvider?.IsActive == true;
            bool physicallyFull = providerActive && chainFree >= sizeBytes && realFree < sizeBytes;
            // Alert on providers that have logical room but no physical space (before eligibility check).
            if (physicallyFull)
            {
                try { if (alertMonitor != null) await alertMonitor.ReportFullAsync(leaf.StorageProviderId, ct); }
                catch { /* best-effort */ }
            }
            bool isEligible = providerActive
                && chainFree > 0
                && realFree >= sizeBytes; // skip physically-full providers
            leafInfos.Add(new LeafAllocationInfo(leaf.Id, leaf.StorageProviderId, chainFree, isEligible));
        }

        // Collect provider IDs that were flagged as physically full during the leaf loop above.
        var fullProviderIds = leafAllocs
            .Where(a =>
            {
                long realFree = a.StorageProvider is not null ? ProviderCapacity.RealFreeBytes(a.StorageProvider) : 0L;
                long chainFreeForA = leafInfos.First(li => li.AllocationId == a.Id).ChainFreeBytes;
                bool providerActive = a.StorageProvider?.IsActive == true;
                return providerActive && chainFreeForA >= sizeBytes && realFree < sizeBytes;
            })
            .Select(a => a.StorageProviderId)
            .Distinct()
            .ToList();

        // 4. Plan chunks across leaves.
        ChunkPlan plan;
        try
        {
            plan = _planner.Plan(leafInfos, sizeBytes);
        }
        catch (UploadQuotaExceededException)
        {
            if (fullProviderIds.Count > 0)
                throw new UploadQuotaExceededException(QuotaMessages.ProviderFull);
            throw new UploadQuotaExceededException(QuotaMessages.NoPart);
        }

        // 5. Reserve quota for all chunks (best-effort rollback on partial failure).
        if (uploadQuota != null)
        {
            var reserved = new List<ChunkPlanEntry>();
            try
            {
                foreach (var chunk in plan.Entries)
                {
                    await uploadQuota.ReserveAllocationAsync(chunk.AllocationId, chunk.SizeBytes, ct);
                    reserved.Add(chunk);
                }
            }
            catch
            {
                foreach (var done in reserved)
                {
                    try { await uploadQuota.ReleaseAllocationAsync(done.AllocationId, done.SizeBytes, CancellationToken.None, done.SizeBytes); }
                    catch { /* best-effort rollback */ }
                }
                throw;
            }
        }

        return plan;
    }

    public async Task<ChunkPlan> PickForVersionAsync(
        DriveRef drive,
        long newSizeBytes,
        IReadOnlyList<FileChunk> currentChunks,
        CancellationToken ct,
        Guid? legacyAllocationId = null,
        long legacyFileSizeBytes = 0)
    {
        // I7: when replacing a legacy (chunk-less) file, release old allocation before reserving new size.
        if (currentChunks.Count == 0 && legacyAllocationId.HasValue && legacyFileSizeBytes > 0 && uploadQuota != null)
            await uploadQuota.ReleaseAllocationAsync(legacyAllocationId.Value, legacyFileSizeBytes, ct);

        var currentTotal = currentChunks.Sum(c => c.SizeBytes);
        var delta = newSizeBytes - currentTotal;

        if (delta == 0)
        {
            // Same size: return plan mirroring current chunks, no DB changes.
            var sameEntries = currentChunks
                .OrderBy(c => c.SequenceNumber)
                .Select((c, i) => new ChunkPlanEntry(i, c.Offset, c.SizeBytes, c.AllocationId, c.StorageProviderId))
                .ToList();
            return new ChunkPlan(sameEntries);
        }

        if (delta < 0)
        {
            // Smaller: plan the reduced chunks without releasing quota at pick time.
            // C8: releasing at Begin causes quota to disappear if the user aborts; defer to Complete or purge.
            var sorted = currentChunks.OrderByDescending(c => c.SequenceNumber).ToList();
            long toRelease = -delta;
            var droppedIds = new HashSet<Guid>();
            Guid? partialId = null;
            long partialReleased = 0L;

            foreach (var chunk in sorted)
            {
                if (toRelease <= 0) break;
                long release = Math.Min(chunk.SizeBytes, toRelease);
                // Quota release is deferred to CompleteAsync / purge — not released here.
                toRelease -= release;
                if (release >= chunk.SizeBytes)
                    droppedIds.Add(chunk.Id);
                else
                {
                    partialId = chunk.Id;
                    partialReleased = release;
                }
            }

            long offset = 0;
            int seq = 0;
            var remaining = new List<ChunkPlanEntry>();
            foreach (var chunk in currentChunks.OrderBy(c => c.SequenceNumber))
            {
                if (droppedIds.Contains(chunk.Id)) continue;
                long size = chunk.Id == partialId ? chunk.SizeBytes - partialReleased : chunk.SizeBytes;
                remaining.Add(new ChunkPlanEntry(seq++, offset, size, chunk.AllocationId, chunk.StorageProviderId));
                offset += size;
            }
            return new ChunkPlan(remaining);
        }

        // delta > 0: plan the delta bytes against available leaf free space.
        var (ownerKind, ownerId) = drive.Kind == DriveKind.Personal
            ? (QuotaOwnerKind.User, drive.OwnerId)
            : (QuotaOwnerKind.DepartmentShared, drive.OwnerId);

        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        if (leafAllocs.Count == 0)
            throw new UploadQuotaExceededException(QuotaMessages.NoPart);

        var leafInfos = new List<LeafAllocationInfo>();
        foreach (var leaf in leafAllocs)
        {
            // chainFree already reflects all previously reserved bytes (including inherited chunks).
            var chainFree = await ComputeChainFreeBytesAsync(leaf, ct);
            long realFree = leaf.StorageProvider is not null ? ProviderCapacity.RealFreeBytes(leaf.StorageProvider) : 0L;
            bool providerActive = leaf.StorageProvider?.IsActive == true;
            bool isEligible = providerActive && chainFree > 0 && realFree >= delta;
            leafInfos.Add(new LeafAllocationInfo(leaf.Id, leaf.StorageProviderId, chainFree, isEligible));
        }

        ChunkPlan deltaPlan;
        try { deltaPlan = _planner.Plan(leafInfos, delta); }
        catch (UploadQuotaExceededException) { throw new UploadQuotaExceededException(QuotaMessages.NoPart); }

        if (uploadQuota != null)
        {
            var reserved = new List<ChunkPlanEntry>();
            try
            {
                foreach (var e in deltaPlan.Entries)
                {
                    await uploadQuota.ReserveAllocationAsync(e.AllocationId, e.SizeBytes, ct);
                    reserved.Add(e);
                }
            }
            catch
            {
                foreach (var done in reserved)
                    try { await uploadQuota.ReleaseAllocationAsync(done.AllocationId, done.SizeBytes, CancellationToken.None, done.SizeBytes); } catch { }
                throw;
            }
        }

        // Build full plan: inherited chunks first, then delta chunks (offsets relative to new file).
        var inheritedEntries = currentChunks
            .OrderBy(c => c.SequenceNumber)
            .Select((c, i) => new ChunkPlanEntry(i, c.Offset, c.SizeBytes, c.AllocationId, c.StorageProviderId))
            .ToList();
        int nextSeq = inheritedEntries.Count;
        var deltaEntries = deltaPlan.Entries
            .Select(e => new ChunkPlanEntry(nextSeq++, currentTotal + e.Offset, e.SizeBytes, e.AllocationId, e.StorageProviderId))
            .ToList();

        return new ChunkPlan([.. inheritedEntries, .. deltaEntries]);
    }

    public async Task<bool> IsUploadLockedAsync(DriveRef drive, CancellationToken ct)
    {
        // Locked when UsedBytes >= QuotaBytes at any level.
        static bool Over(long quota, long used) => used >= quota;

        // Level 1: Drive owner total.
        if (drive.Kind == DriveKind.Personal)
        {
            var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(q => q.UserId == drive.OwnerId, ct);
            if (userQuota is not null && Over(userQuota.QuotaBytes, userQuota.UsedBytes))
                return true;
        }
        else
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.OwnerId, ct);
            if (dept is not null && Over(dept.SharedQuotaBytes, dept.SharedUsedBytes))
                return true;
        }

        // Level 2: Department total (personal drive users belong to a department).
        if (drive.DepartmentId.HasValue)
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.DepartmentId.Value, ct);
            if (dept is not null && Over(dept.QuotaBytes, dept.UsedBytes))
                return true;
        }

        // Level 3: Tenant total.
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == drive.TenantId, ct);
        if (tenant is not null && Over(tenant.StorageQuotaBytes, tenant.StorageUsedBytes))
            return true;

        return false;
    }

    public async Task<long> GetUploadableBytesAsync(DriveRef drive, CancellationToken ct)
    {
        // 0 if any level locked.
        if (await IsUploadLockedAsync(drive, ct))
            return 0L;

        // levelRoom = min(quota - used) at all 3 levels.
        long levelRoom = long.MaxValue;

        if (drive.Kind == DriveKind.Personal)
        {
            var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(q => q.UserId == drive.OwnerId, ct);
            if (userQuota is not null)
                levelRoom = Math.Min(levelRoom, Math.Max(0L, userQuota.QuotaBytes - userQuota.UsedBytes));
        }
        else
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.OwnerId, ct);
            if (dept is not null)
                levelRoom = Math.Min(levelRoom, Math.Max(0L, dept.SharedQuotaBytes - dept.SharedUsedBytes));
        }

        if (drive.DepartmentId.HasValue)
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.DepartmentId.Value, ct);
            if (dept is not null)
                levelRoom = Math.Min(levelRoom, Math.Max(0L, dept.QuotaBytes - dept.UsedBytes));
        }

        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == drive.TenantId, ct);
        if (tenant is not null)
            levelRoom = Math.Min(levelRoom, Math.Max(0L, tenant.StorageQuotaBytes - tenant.StorageUsedBytes));

        if (levelRoom == long.MaxValue) levelRoom = 0;

        // bestExisting = max chainFree of active parts for this drive owner.
        var (ownerKind, ownerId) = drive.Kind == DriveKind.Personal
            ? (QuotaOwnerKind.User, drive.OwnerId)
            : (QuotaOwnerKind.DepartmentShared, drive.OwnerId);

        var leafAllocs = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => a.OwnerKind == ownerKind && a.OwnerId == ownerId)
            .Include(a => a.StorageProvider)
            .ToListAsync(ct);

        long sumLeafFree = 0L;
        foreach (var leaf in leafAllocs)
        {
            if (leaf.StorageProvider?.IsActive != true) continue;
            var chainFree = await ComputeChainFreeBytesAsync(leaf, ct);
            sumLeafFree += Math.Max(0L, chainFree);
        }

        return Math.Min(levelRoom, sumLeafFree);
    }

    // ── Private helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// true khi used + sizeBytes > quota ở bất kỳ cấp nào (size-aware lock check).
    /// </summary>
    private async Task<bool> IsExceedingWithSizeAsync(DriveRef drive, long sizeBytes, CancellationToken ct)
    {
        static bool WouldExceed(long quota, long used, long size) => used + size > quota;

        if (drive.Kind == DriveKind.Personal)
        {
            var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(q => q.UserId == drive.OwnerId, ct);
            if (userQuota is not null && WouldExceed(userQuota.QuotaBytes, userQuota.UsedBytes, sizeBytes))
                return true;
        }
        else
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.OwnerId, ct);
            if (dept is not null && WouldExceed(dept.SharedQuotaBytes, dept.SharedUsedBytes, sizeBytes))
                return true;
        }

        if (drive.DepartmentId.HasValue)
        {
            var dept = await db.Departments.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == drive.DepartmentId.Value, ct);
            if (dept is not null && WouldExceed(dept.QuotaBytes, dept.UsedBytes, sizeBytes))
                return true;
        }

        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == drive.TenantId, ct);
        if (tenant is not null && WouldExceed(tenant.StorageQuotaBytes, tenant.StorageUsedBytes, sizeBytes))
            return true;

        return false;
    }

    /// <summary>ChainFreeBytes = min(Granted − Used) over leaf + ancestors.</summary>
    private async Task<long> ComputeChainFreeBytesAsync(QuotaAllocation leaf, CancellationToken ct)
    {
        long minFree = leaf.GrantedBytes - leaf.UsedBytes;
        var current = leaf;

        while (current.ParentAllocationId.HasValue)
        {
            var parent = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == current.ParentAllocationId.Value, ct);
            if (parent is null) break;
            long parentFree = parent.GrantedBytes - parent.UsedBytes;
            if (parentFree < minFree) minFree = parentFree;
            current = parent;
        }

        return minFree;
    }

    private async Task<Dictionary<Guid, DateTime>> LoadRootCreatedAtsAsync(
        IEnumerable<QuotaAllocation> rows, CancellationToken ct)
    {
        var list = rows.ToList();
        if (list.Count == 0) return new Dictionary<Guid, DateTime>();

        var rootIds = list.Select(a => a.RootAllocationId).Distinct().ToList();
        var selfRoot = list.Where(a => a.RootAllocationId == a.Id)
            .ToDictionary(a => a.Id, a => a.CreatedAt);

        var missingIds = rootIds.Where(id => !selfRoot.ContainsKey(id)).ToList();
        if (missingIds.Count == 0) return selfRoot;

        var fromDb = await db.QuotaAllocations
            .IgnoreQueryFilters()
            .Where(a => missingIds.Contains(a.Id))
            .Select(a => new { a.Id, a.CreatedAt })
            .ToListAsync(ct);

        foreach (var r in fromDb)
            selfRoot[r.Id] = r.CreatedAt;

        return selfRoot;
    }
}
