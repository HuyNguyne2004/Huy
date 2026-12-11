using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Search;

/// <summary>
/// Giải quyết nguồn đọc nội dung file cho pipeline AI.
/// Chọn nguồn theo cấu trúc lưu trữ: MinIO buffer, mảnh phân tán, hoặc provider legacy.
/// Không gọi ClamAV, không ghi trạng thái file.
/// </summary>
public sealed class AiContentSourceResolver(
    AppDbContext db,
    IMinioBufferService minio,
    IChunkAggregateReaderFactory chunkReaderFactory,
    IStorageServiceFactory storageFactory)
{
    /// <summary>
    /// Mở stream đọc toàn bộ nội dung file. Caller chịu trách nhiệm dispose stream.
    /// Ném <see cref="InvalidOperationException"/> với mã CONTENT_SOURCE_UNAVAILABLE:* nếu không mở được.
    /// </summary>
    public async Task<Stream> OpenAsync(FileEntry file, FileContentVersion version, CancellationToken ct)
    {
        // Kiểm quyền sở hữu: version phải thuộc đúng tenant và file
        if (version.TenantId != file.TenantId || version.FileId != file.Id)
            throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:TENANT_MISMATCH");

        try
        {
            // File còn trên MinIO buffer (Staging) → tải trực tiếp từ MinIO
            if (version.MinioObjectKey is not null)
                return await minio.DownloadAsync(version.MinioObjectKey, ct);

            // File đã phân mảnh lên provider (Persisted với FileChunk)
            var chunks = await db.FileChunks.AsNoTracking()
                .Where(c => c.FileContentVersionId == version.Id)
                .OrderBy(c => c.SequenceNumber)
                .ToListAsync(ct);

            if (chunks.Count > 0)
            {
                // Mảnh chưa OnDrive (còn Pending hoặc Failed) mà không có MinioObjectKey → bất thường
                if (chunks.Any(c => c.Status != ChunkStatus.OnDrive))
                    throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:CHUNKS_NOT_PERSISTED");

                // Kiểm từng provider trước khi mở: phải tồn tại, IsActive, hỗ trợ Range read
                var providerIds = chunks
                    .Where(c => c.StorageProviderId.HasValue)
                    .Select(c => c.StorageProviderId!.Value)
                    .Distinct()
                    .ToList();
                var providers = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .Where(p => providerIds.Contains(p.Id))
                    .ToListAsync(ct);

                foreach (var pid in providerIds)
                {
                    var provider = providers.FirstOrDefault(p => p.Id == pid);
                    if (provider is null || !provider.IsActive)
                        throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_INACTIVE");

                    // Kiểm adapter hỗ trợ Range (Drive providers triển khai IRangeObjectStorage)
                    var svc = storageFactory.CreateService(provider);
                    if (svc is not IRangeObjectStorage)
                        throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_UNSUPPORTED");
                }

                // Ghép mảnh và đọc toàn bộ nội dung qua ChunkAggregateReader
                var reader = await chunkReaderFactory.CreateAsync(version.Id, ct);
                return await reader.OpenRangeAsync(version.ObjectKey, 0, version.SizeBytes, ct);
            }

            // File legacy: không có MinioObjectKey, không có FileChunk → provider đơn
            if (version.ProviderId is null)
                throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:NO_PROVIDER");

            var legacyProvider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == version.ProviderId, ct);
            if (legacyProvider is null || !legacyProvider.IsActive)
                throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_INACTIVE");

            var storage = storageFactory.CreateService(legacyProvider);
            return await storage.DownloadFileAsync(version.ObjectKey, ct);
        }
        catch (InvalidOperationException) { throw; }
        catch (IOException ex)
        {
            // Lỗi đọc/kết nối (NoSuchKey, stream bị đứt, v.v.)
            throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:IO_ERROR", ex);
        }
        catch (HttpRequestException ex)
        {
            // Lỗi HTTP khi gọi provider API
            throw new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:NETWORK_ERROR", ex);
        }
    }
}
