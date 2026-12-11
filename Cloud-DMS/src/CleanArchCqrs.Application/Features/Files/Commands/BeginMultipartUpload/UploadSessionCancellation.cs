using System.Data;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

// No provider calls inside accounting transactions. Original amounts remain durable for recovery/audit.
public sealed class UploadSessionCancellation(IApplicationDbContext db, UploadQuota quota)
{
    public async Task<bool> CancelAsync(FileUploadSession session, FileUploadStatus terminalStatus, CancellationToken ct,
        bool includeCompleting = false, Guid? completionOwner = null, string? cleanupKey = null)
    {
        if (terminalStatus is not (FileUploadStatus.Failed or FileUploadStatus.Expired))
            throw new ArgumentOutOfRangeException(nameof(terminalStatus));
        if (db.Database.CurrentTransaction is not null) return await CancelCoreAsync(session, terminalStatus, ct, includeCompleting, completionOwner, cleanupKey);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var changed = await CancelCoreAsync(session, terminalStatus, ct, includeCompleting, completionOwner, cleanupKey);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return changed;
        });
    }

    private async Task<bool> CancelCoreAsync(FileUploadSession input, FileUploadStatus terminal, CancellationToken ct,
        bool includeCompleting, Guid? completionOwner, string? cleanupKey)
    {
        var query = db.FileUploadSessions.IgnoreQueryFilters().Where(s => s.Id == input.Id && s.TenantId == input.TenantId
            && s.QuotaReleasedAt == null && (s.Status == FileUploadStatus.Pending || includeCompleting && s.Status == FileUploadStatus.Completing)
            && (!completionOwner.HasValue || s.CompletionOwnerId == completionOwner));
        var now = DateTimeOffset.UtcNow;
        if (terminal == FileUploadStatus.Expired)
            query = query.Where(s => s.Status == FileUploadStatus.Pending && s.ExpiresAt <= now
                || s.Status == FileUploadStatus.Completing && s.CompletionLeaseExpiresAt <= now);
        if (db.Database.IsRelational())
        {
            if (await query.ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, terminal).SetProperty(s => s.QuotaReleasedAt, now)
                .SetProperty(s => s.CleanupObjectKey, cleanupKey), ct) != 1) return false;
        }
        else
        {
            var tracked = await query.SingleOrDefaultAsync(ct);
            if (tracked is null) return false;
            tracked.Status = terminal; tracked.QuotaReleasedAt = now; tracked.CleanupObjectKey = cleanupKey;
        }
        // Reload the durable reservation, not a stale caller snapshot (e.g. replacement delta).
        var current = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == input.Id, ct);
        if (!db.Database.IsRelational()) current = db.FileUploadSessions.Local.Single(s => s.Id == input.Id);
        if (current.QuotaAllocationId.HasValue)
            await quota.ReleaseAllocationAsync(current.QuotaAllocationId.Value, current.QuotaReservedBytes, ct, 0);
        else
            await quota.ReleaseAsync(current.TenantId, current.DepartmentId, current.QuotaUserId, current.ProviderId.GetValueOrDefault(), current.QuotaReservedBytes, ct, 0);
        // Synchronize only session state. Never overwrite counters with stale tracked entities.
        foreach (var entry in db.ChangeTracker.Entries<FileUploadSession>().Where(e => e.Entity.Id == current.Id))
        {
            entry.Entity.Status = terminal; entry.Entity.QuotaReleasedAt = now; entry.Entity.CleanupObjectKey = cleanupKey;
        }
        return true;
    }

    public async Task<bool> CleanupAsync(FileUploadSession session, IMultipartObjectStorage storage, CancellationToken ct)
    {
        var current = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == session.Id, ct);
        if (current.Status is not (FileUploadStatus.Failed or FileUploadStatus.Expired)) return false;
        if (current.StorageCleanedAt.HasValue) return true;
        var key = current.CleanupObjectKey ?? current.ObjectKey;
        var info = await storage.InspectAsync(key, ct);
        if (info is null && current.CleanupObjectKey is null)
        {
            var resolved = await storage.ResolveCompletedAsync(current.ObjectKey, current.MultipartUploadId, current.ReservedBytes, ct);
            if (resolved is not null) { key = resolved.ObjectKey; info = await storage.InspectAsync(key, ct); }
        }
        if (await db.FileContentVersions.IgnoreQueryFilters().AnyAsync(v => v.ProviderId == current.ProviderId && v.ObjectKey == key
            && v.PhysicalStorageDeletedAt == null, ct)) return false;
        if (info is not null)
        {
            if (storage is not IStorageService objects || !await objects.DeleteFileAsync(key, ct)) return false;
        }
        else await storage.AbortAsync(current.ObjectKey, current.MultipartUploadId, ct);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var claim = db.FileUploadSessions.IgnoreQueryFilters().Where(s => s.Id == current.Id
                && (s.Status == FileUploadStatus.Failed || s.Status == FileUploadStatus.Expired)
                && s.QuotaReleasedAt != null && s.StorageReservationReleasedAt == null);
            int changed;
            if (db.Database.IsRelational())
                changed = await claim.ExecuteUpdateAsync(u => u.SetProperty(s => s.StorageReservationReleasedAt, DateTimeOffset.UtcNow), ct);
            else
            {
                var row = await claim.SingleOrDefaultAsync(ct); changed = row is null ? 0 : 1;
                if (row is not null) row.StorageReservationReleasedAt = DateTimeOffset.UtcNow;
            }
            if (changed == 1)
            {
                await quota.ReleaseAsync(current.TenantId, current.DepartmentId, current.QuotaUserId, current.ProviderId.GetValueOrDefault(), 0, ct, current.ProviderReservedBytes);
                await quota.ReleaseStagingAsync(current.ProviderId.GetValueOrDefault(), current.ReservedBytes, ct);
            }
            if (db.Database.IsRelational())
                await db.FileUploadSessions.IgnoreQueryFilters().Where(s => s.Id == current.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.StorageCleanedAt, DateTimeOffset.UtcNow), ct);
            else (await db.FileUploadSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == current.Id, ct)).StorageCleanedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
        });
    }
}
