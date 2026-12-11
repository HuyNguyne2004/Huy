using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Search;

/// <summary>
/// Pipeline lập chỉ mục AI: đọc file từ MinIO/provider, tính hash, trích văn bản,
/// chunk và công bố generation. Không gọi ClamAV, không ghi trạng thái file.
/// Chỉ dành cho route AiIndex do IndexRouting.Decide quyết định.
/// </summary>
public sealed class AiIndexPipeline(
    AppDbContext db,
    AiContentSourceResolver resolver,
    IFileTextExtractor extractor,
    IAiChatContextConfig aiConfig,
    // Dùng lại BuildAndStageGenerationAsync, ExtractArchiveMembersAsync, PublishGenerationAsync từ processor
    DocumentIndexProcessor processor)
{
    public async Task RunAsync(
        FileEntry file, FileContentVersion version,
        DocumentOutboxMessage message, Guid leaseOwner, CancellationToken ct)
    {
        // Kiểm điều kiện trước khi đọc (bảo vệ INV-2: không ghi trạng thái file)
        if (version.ScanStatus != FileScanStatus.Clean)
            return;

        // File quá lớn → hoàn tất job mà không đọc nội dung (REQ-AIM-15, D6)
        if (version.SizeBytes > aiConfig.MaxFileBytes)
            return;

        var path = Path.Combine(Path.GetTempPath(), $"dms-ai-{Guid.NewGuid():N}");
        TextExtractionResult extraction;
        var analysisStarted = DateTimeOffset.UtcNow;

        try
        {
            // Dùng System.IO.FileShare tường minh để tránh xung đột tên với Domain entity
            await using var captured = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
                System.IO.FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

            // Mở nguồn theo cấu trúc lưu trữ (MinIO, mảnh phân tán, hoặc provider đơn)
            await using var source = await resolver.OpenAsync(file, version, ct);
            using var hashing = new HashingCaptureStream(source, captured, aiConfig.MaxFileBytes);

            // Đọc toàn bộ nội dung qua HashingCaptureStream vào file tạm
            await hashing.CopyToAsync(Stream.Null, ct);

            // Kiểm toàn vẹn: đúng kích thước và (nếu có) đúng hash SHA-256 (INV-4, INV-5)
            if (!hashing.ReachedEnd || hashing.BytesRead != version.SizeBytes)
                throw new InvalidOperationException("AI_CONTENT_INTEGRITY_FAILED");
            if (version.Hash.Length > 0)
            {
                var actualHash = hashing.FinishHash();
                if (actualHash != version.Hash)
                    throw new InvalidOperationException("AI_CONTENT_INTEGRITY_FAILED");
            }

            captured.Position = 0;
            var archiveKind = await ResolveArchiveKindAsync(file, version, ct);

            if (archiveKind is not null)
            {
                // Gói nén: trích văn bản từng thành viên
                try
                {
                    extraction = await processor.ExtractArchiveMembersAsync(captured, ct);
                }
                catch (System.IO.InvalidDataException)
                {
                    // Gói ZIP hỏng → ghi generation Failed (REQ-AIM-13 xử lý ARCHIVE_INVALID)
                    throw new InvalidOperationException("ARCHIVE_INVALID");
                }
            }
            else
            {
                // File đơn: trích văn bản trực tiếp
                extraction = hashing.BytesRead > DocumentIndexOptions.AnalysisBytes
                    ? new TextExtractionResult("application/octet-stream", [], true, "ANALYSIS_BYTE_LIMIT")
                    : await extractor.ExtractAsync(captured, file.Name, ct);
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }

        // Dựng generation, chunk, stage Qdrant (dùng lại code chung với luồng legacy)
        var generation = await processor.BuildAndStageGenerationAsync(
            file, version, extraction, analysisStarted, message, leaseOwner, ct);
        if (generation is null) return;

        // Công bố bằng CAS AI (không dùng StorageKey/ProviderId)
        await processor.PublishGenerationAsync(file, version.Id, generation, message, leaseOwner, ct);

        // Dọn các version generation cũ
        await processor.CleanupRetiredAsync(file, message, leaseOwner, ct);
    }

    /// <summary>
    /// Xác định loại gói nén: ưu tiên file.ArchiveKind,
    /// nếu null thì tra FileUploadSession theo ContentType (multipart MinIO, REQ-AIM-14).
    /// </summary>
    private async Task<string?> ResolveArchiveKindAsync(FileEntry file, FileContentVersion version, CancellationToken ct)
    {
        if (file.ArchiveKind is not null)
            return file.ArchiveKind;

        if (version.MinioObjectKey is null)
            return null;

        // Với file multipart MinIO, loại gói được lưu trong ContentType của FileUploadSession
        var session = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(s =>
                s.TenantId == file.TenantId
                && s.FileId == file.Id
                && s.DocumentVersion == version.DocumentVersion
                && s.MinioObjectKey == version.MinioObjectKey, ct);

        const string prefix = "application/x-clouddms-zip-";
        if (session?.ContentType?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
            return session.ContentType[prefix.Length..];

        return null;
    }
}
