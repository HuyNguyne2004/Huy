using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Chọn phần quota phù hợp để upload và kiểm tra trạng thái khoá.
/// </summary>
public interface IQuotaPlacementService
{
    /// <summary>
    /// Lập kế hoạch phân mảnh file, dặt trước quota cho tất cả chunk và trả về ChunkPlan.
    /// Ném <see cref="Files.Commands.UploadFile.UploadQuotaExceededException"/> với thông báo:
    ///   "Đã vượt hạn mức lưu trữ, không thể tải lên."  khi IsLocked ở bất kỳ cấp nào,
    ///   "Không còn phần dung lượng nào đủ chỗ cho tệp này."  khi PickForUpload trả null.
    /// </summary>
    Task<ChunkPlan> PickAsync(DriveRef drive, long sizeBytes, CancellationToken ct);

    /// <summary>
    /// Lập kế hoạch quota cho phiên bản mới kế thừa chunk từ phiên bản hiện tại (spec 5.6.1).
    /// – Lớn hơn: đặt chỗ chỉ phần delta trên không gian lá còn lại.
    /// – Nhỏ hơn: hoàn trả delta từ chunk cuối (thứ tự ngược SequenceNumber).
    /// – Bằng nhau: trả plan sao chép chunk cũ, không thay đổi DB.
    /// Trả về ChunkPlan cho TOÀN BỘ phiên bản mới (chunk kế thừa + chunk delta nếu có).
    /// </summary>
    Task<ChunkPlan> PickForVersionAsync(
        DriveRef drive,
        long newSizeBytes,
        IReadOnlyList<FileChunk> currentChunks,
        CancellationToken ct,
        Guid? legacyAllocationId = null,
        long legacyFileSizeBytes = 0);

    /// <summary>
    /// true khi ở bất kỳ cấp nào (chủ Drive, Department, Tenant) có UsedBytes >= QuotaBytes.
    /// </summary>
    Task<bool> IsUploadLockedAsync(DriveRef drive, CancellationToken ct);

    /// <summary>
    /// Dung lượng tối đa (bytes) người dùng có thể tải lên ngay bây giờ.
    /// 0 nếu bất kỳ cấp nào đã khoá. Không xét dung lượng thật của provider (spec 2.6).
    /// </summary>
    Task<long> GetUploadableBytesAsync(DriveRef drive, CancellationToken ct);
}
