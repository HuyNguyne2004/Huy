using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Infrastructure.Search;

/// <summary>
/// Thêm yêu cầu lập chỉ mục AI vào outbox DocumentOutboxMessages.
/// Chỉ Add vào DbContext, caller gọi SaveChanges sau để commit cùng transaction chính.
/// </summary>
public sealed class AiIndexRequestWriter(
    AppDbContext db,
    IAiChatContextConfig aiConfig,
    IOptions<DocumentIndexOptions> indexOptions,
    DocumentIndexSignal signal) : IAiIndexRequestWriter
{
    public async Task<IReadOnlyCollection<Guid>> EnqueueIfNeededAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)
    {
        if (fileIds.Count == 0) return [];

        // Lấy version hiện tại của từng file: chỉ file Clean, kích thước ≤ MaxFileBytes
        var versions = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .Join(db.FileEntries.IgnoreQueryFilters(),
                v => new { v.TenantId, v.FileId, v.DocumentVersion },
                f => new { f.TenantId, FileId = f.Id, f.DocumentVersion },
                (v, f) => new { v.Id, v.TenantId, v.FileId, v.DocumentVersion, v.SizeBytes, v.ScanStatus, f.Lifecycle, f.IsDeleted })
            .Where(x => x.TenantId == tenantId && fileIds.Contains(x.FileId)
                && x.ScanStatus == FileScanStatus.Clean
                && x.SizeBytes <= aiConfig.MaxFileBytes
                && x.Lifecycle == FileLifecycle.Active && !x.IsDeleted)
            .ToListAsync(ct);

        if (versions.Count == 0) return [];

        // Tính idempotency key theo file + version hiện tại
        var keys = versions.Select(v => $"ai-index:{v.FileId:N}:{v.DocumentVersion}").ToList();

        // Tìm outbox message hiện có (Pending/Processing) → đã có, không cần thêm
        var existingPending = await db.DocumentOutboxMessages.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.TenantId == tenantId && keys.Contains(m.IdempotencyKey)
                && (m.Status == DocumentOutboxStatus.Pending || m.Status == DocumentOutboxStatus.Processing))
            .Select(m => m.IdempotencyKey)
            .ToListAsync(ct);

        // Tìm outbox message Completed/Failed → đặt lại Pending để thử lại
        var staleMessages = await db.DocumentOutboxMessages.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && keys.Contains(m.IdempotencyKey)
                && (m.Status == DocumentOutboxStatus.Completed || m.Status == DocumentOutboxStatus.Failed))
            .ToListAsync(ct);

        foreach (var msg in staleMessages)
        {
            // Reset để kích hoạt lại lập chỉ mục
            msg.Status = DocumentOutboxStatus.Pending;
            msg.AttemptCount = 0;
            msg.NextAttemptAt = DateTimeOffset.UtcNow;
            msg.FailureCode = null;
            msg.CompletedAt = null;
        }

        var existingKeys = new HashSet<string>(existingPending.Concat(staleMessages.Select(m => m.IdempotencyKey)));
        var enqueued = new List<Guid>();

        foreach (var v in versions)
        {
            var key = $"ai-index:{v.FileId:N}:{v.DocumentVersion}";
            if (existingKeys.Contains(key)) { enqueued.Add(v.FileId); continue; }

            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = tenantId,
                FileId = v.FileId,
                EventType = "DocumentAiIndexRequested",
                DocumentVersion = v.DocumentVersion,
                IdempotencyKey = key,
                Status = DocumentOutboxStatus.Pending,
                AttemptCount = 0,
                NextAttemptAt = DateTimeOffset.UtcNow
            });
            enqueued.Add(v.FileId);
        }

        return enqueued.Distinct().ToArray();
    }

    /// <summary>Báo có job mới sau khi caller đã SaveChanges thành công.</summary>
    public void Signal() => signal.Release();
}
