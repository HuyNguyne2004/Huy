using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IMinioBufferService
{
    bool IsEnabled { get; }
    Task<string> BeginMultipartAsync(string objectKey, string contentType, CancellationToken ct);
    Task<Uri> PresignPartAsync(string objectKey, string uploadId, int partNumber, TimeSpan ttl, CancellationToken ct);
    Task CompleteMultipartAsync(string objectKey, string uploadId, IReadOnlyList<MultipartPart> parts, CancellationToken ct);
    /// <summary>Các phần buffer đã nhận, theo thứ tự PartNumber. Dùng khi client không gửi manifest.</summary>
    Task<IReadOnlyList<MultipartPart>> ListPartsAsync(string objectKey, string uploadId, CancellationToken ct);
    Task<Stream> OpenRangeAsync(string objectKey, long offset, long length, CancellationToken ct);
    Task<Stream> DownloadAsync(string objectKey, CancellationToken ct);
    Task DeleteAsync(string objectKey, CancellationToken ct);
    Task PutAsync(string objectKey, Stream stream, string contentType, CancellationToken ct);
    Task<long> GetUsedBytesAsync(CancellationToken ct);
    bool ExceedsCapacity(long currentUsedBytes, long additionalBytes);
}
