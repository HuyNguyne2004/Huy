namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Thêm yêu cầu lập chỉ mục AI vào outbox. Chỉ Add vào DbContext, không gọi SaveChanges —
/// caller chịu trách nhiệm commit cùng transaction chính rồi gọi Signal().
/// </summary>
public interface IAiIndexRequestWriter
{
    /// <summary>
    /// Kiểm và thêm yêu cầu lập chỉ mục cho các fileId. Lọc file chưa đủ điều kiện
    /// (ScanStatus != Clean, SizeBytes > MaxFileBytes). Trả về tập fileId đã xếp hàng.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> EnqueueIfNeededAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct);

    /// <summary>Báo hiệu worker có job mới (gọi sau khi SaveChanges thành công).</summary>
    void Signal();
}
