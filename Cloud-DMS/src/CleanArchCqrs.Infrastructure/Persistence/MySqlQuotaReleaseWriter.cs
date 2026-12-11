using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Persistence;

public sealed class MySqlQuotaReleaseWriter(AppDbContext db) : IQuotaReleaseWriter
{
    public async Task ReleaseAsync(FileEntry file, CancellationToken ct)
    {
        // File nhiều chunk: bytes nằm trên nhiều QuotaAllocation, còn FileEntry.QuotaAllocationId
        // chỉ là allocation của chunk ĐẦU. Release theo một allocation duy nhất sẽ bị kẹp về 0 và
        // bỏ kẹt phần trên các allocation còn lại. Mỗi lần gọi ReleaseAllocationAsync trừ đúng
        // phần của nó ở cả 4 cấp, nên gọi một lần cho mỗi allocation là khớp tổng.
        var chunks = await db.FileChunks.AsNoTracking()
            .Where(c => db.FileContentVersions.IgnoreQueryFilters()
                .Any(v => v.Id == c.FileContentVersionId
                       && v.FileId == file.Id
                       && v.DocumentVersion == file.DocumentVersion))
            .Select(c => new { c.AllocationId, c.SizeBytes })
            .ToListAsync(ct);

        // Chỉ đi đường chunk khi tổng khớp SizeBytes; lệch thì giữ hành vi cũ để không làm sai thêm.
        if (chunks.Count > 0 && chunks.Sum(c => c.SizeBytes) == file.SizeBytes)
        {
            var chunkQuota = new UploadQuota(db);
            foreach (var group in chunks.GroupBy(c => c.AllocationId))
                await chunkQuota.ReleaseAllocationAsync(group.Key, group.Sum(c => c.SizeBytes), ct);
            return;
        }

        // Đường mới: file có QuotaAllocationId và dòng phân bổ vẫn còn tồn tại.
        if (file.QuotaAllocationId.HasValue)
        {
            var exists = await db.QuotaAllocations.IgnoreQueryFilters()
                .AnyAsync(a => a.Id == file.QuotaAllocationId.Value, ct);
            if (exists)
            {
                var quota = new UploadQuota(db);
                await quota.ReleaseAllocationAsync(file.QuotaAllocationId.Value, file.SizeBytes, ct);
                return;
            }
            // Dòng không còn tồn tại → rơi xuống đường file cũ bên dưới
        }

        // Legacy path: file has no QuotaAllocationId (seed data / pre-Task7 uploads).
        await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == file.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.StorageUsedBytes,
                t => t.StorageUsedBytes > file.SizeBytes ? t.StorageUsedBytes - file.SizeBytes : 0), ct);

        var departmentId = file.OwningDepartmentId ?? file.DepartmentId;
        if (!departmentId.HasValue)
            departmentId = await db.Users.IgnoreQueryFilters().Where(u => u.TenantId == file.TenantId && u.Id == file.OwnerId)
                .Select(u => u.DepartmentId).SingleOrDefaultAsync(ct);
        if (departmentId.HasValue)
        {
            await db.Departments.IgnoreQueryFilters().Where(d => d.TenantId == file.TenantId && d.Id == departmentId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes,
                    d => d.UsedBytes > file.SizeBytes ? d.UsedBytes - file.SizeBytes : 0), ct);
        }

        var quotaId = await db.UserStorageQuotas.IgnoreQueryFilters()
            .Where(q => q.UserId == file.OwnerId && db.Users.IgnoreQueryFilters()
                .Any(u => u.Id == q.UserId && u.TenantId == file.TenantId))
            .Select(q => q.Id).SingleOrDefaultAsync(ct);
        if (quotaId != Guid.Empty)
        {
            await db.UserStorageQuotas.IgnoreQueryFilters().Where(q => q.Id == quotaId)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.UsedBytes,
                    q => q.UsedBytes > file.SizeBytes ? q.UsedBytes - file.SizeBytes : 0), ct);
        }

        // Provider capacity is shared across tenants; the file's provider ID is authoritative.
        if (file.StorageProviderId.HasValue)
        {
            await db.StorageProviders.IgnoreQueryFilters().Where(p => p.Id == file.StorageProviderId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes,
                    p => p.UsedCapacityBytes > file.SizeBytes ? p.UsedCapacityBytes - file.SizeBytes : 0), ct);
        }
    }
}
