using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.DownloadFileVersion;

public class DownloadFileVersionQueryHandler(
    IApplicationDbContext db,
    IStorageServiceFactory storageFactory,
    IChunkAggregateReaderFactory chunkReaderFactory,
    IMinioBufferService minio,
    IFileAccessContextResolver contextResolver,
    IFileAccessService access,
    IZipRangeExtractor? archiveExtractor = null)
    : IRequestHandler<DownloadFileVersionQuery, Result<DownloadFileResult>>
{
    public async Task<Result<DownloadFileResult>> Handle(DownloadFileVersionQuery request, CancellationToken ct)
    {
        var context = await contextResolver.ResolveContextAsync(ct);

        var grant = await access.CheckAsync(context, request.FileId, PermissionNames.FileRead, ct);
        if (grant is null)
        {
            var isTooLarge = await db.FileEntries.IgnoreQueryFilters().AnyAsync(f =>
                f.Id == request.FileId && f.TenantId == context.TenantId && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active && f.ScanStatus == "TooLargeToScan", ct)
                || await db.FileContentVersions.IgnoreQueryFilters().AnyAsync(v =>
                v.FileId == request.FileId && v.TenantId == context.TenantId && v.DocumentVersion == request.DocumentVersion
                && v.ScanStatus == FileScanStatus.TooLargeToScan, ct);

            if (isTooLarge)
            {
                var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(t => t.Id == context.TenantId, ct);

                if (tenant != null && tenant.AllowUnscannedLargeFileDownload)
                {
                    grant = await access.CheckUnscannedDownloadAsync(context, request.FileId, ct);
                }
            }

            if (grant is null)
                return Result<DownloadFileResult>.Failure("Bạn không có quyền tải tệp tin này.");
        }

        var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == request.FileId && f.TenantId == context.TenantId && !f.IsDeleted, ct);

        if (file is null)
            return Result<DownloadFileResult>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");

        var content = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(v => v.FileId == file.Id && v.DocumentVersion == request.DocumentVersion
                && v.TenantId == context.TenantId, ct);

        if (content is null)
            return Result<DownloadFileResult>.Failure("Phiên bản tệp tin được yêu cầu không tồn tại.");

        if (content.PhysicalStorageDeletedAt != null)
            return Result<DownloadFileResult>.Failure("Phiên bản này đã bị giải phóng dung lượng vật lý khỏi hệ thống lưu trữ và không thể tải xuống.");

        string fileName = file.Name;
        if (content.DocumentVersion != file.DocumentVersion)
        {
            var ext = Path.GetExtension(file.Name);
            var baseName = Path.GetFileNameWithoutExtension(file.Name);
            fileName = $"{baseName}_v{content.DocumentVersion}{ext}";
        }

        // MinIO buffer: file not yet distributed to drives (MinioObjectKey != null is the sole discriminator)
        if (!string.IsNullOrEmpty(content.MinioObjectKey))
        {
            Stream minioStream;
            try { minioStream = await minio.DownloadAsync(content.MinioObjectKey, ct); }
            catch { return Result<DownloadFileResult>.Failure("Không thể tải phiên bản tệp tin từ kho lưu trữ đám mây."); }
            try { await access.AssertStillValidAsync(context, new[] { grant }, ct); }
            catch { await minioStream.DisposeAsync(); throw; }
            return Result<DownloadFileResult>.Success(new DownloadFileResult(minioStream, fileName, content.ContentType));
        }

        // C2: check chunks BEFORE provider lookup — distributed files have null ProviderId until chunks are OnDrive.
        var chunkCount = await db.FileChunks.AsNoTracking()
            .CountAsync(c => c.FileContentVersionId == content.Id, ct);

        var provider = chunkCount == 0
            ? await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == content.ProviderId && p.IsActive, ct)
            : null;

        if (provider is null && chunkCount == 0)
            return Result<DownloadFileResult>.Failure("Kho lưu trữ chứa phiên bản này không khả dụng.");

        // Hỗ trợ giải nén tệp đơn từ gói ZIP (ArchiveKind == "file")
        if (file.ArchiveKind == "file")
        {
            var member = await db.ArchiveMembers.AsNoTracking().FirstOrDefaultAsync(m => m.TenantId == context.TenantId
                && m.PackageFileId == file.Id && m.DocumentVersion == content.DocumentVersion && !m.IsDirectory, ct);

            if (member != null && archiveExtractor != null)
            {
                IRangeObjectStorage? ranged = null;
                if (chunkCount > 0)
                {
                    try { ranged = await chunkReaderFactory.CreateAsync(content.Id, ct); }
                    catch { /* fall through to main download */ }
                }
                else
                {
                    var svc = storageFactory.CreateService(provider);
                    if (svc is IRangeObjectStorage r) ranged = r;
                    else (svc as IDisposable)?.Dispose();
                }

                if (ranged is not null)
                {
                    try
                    {
                        var extractedStream = new OwnedReadStream(await archiveExtractor.OpenEntryAsync(ranged, content.ObjectKey,
                            content.SizeBytes, member.Path, member.SizeBytes, ct), ranged as IDisposable);
                        return Result<DownloadFileResult>.Success(new DownloadFileResult(extractedStream, fileName, file.ContentType));
                    }
                    catch
                    {
                        (ranged as IDisposable)?.Dispose();
                    }
                }
            }
        }

        Stream stream;
        if (chunkCount > 0)
        {
            IRangeObjectStorage reader;
            try { reader = await chunkReaderFactory.CreateAsync(content.Id, ct); }
            catch { return Result<DownloadFileResult>.Failure("Không thể tải phiên bản tệp tin từ kho lưu trữ đám mây."); }
            try { stream = await reader.OpenRangeAsync(content.ObjectKey, 0, content.SizeBytes, ct); }
            catch { (reader as IDisposable)?.Dispose(); return Result<DownloadFileResult>.Failure("Không thể tải phiên bản tệp tin từ kho lưu trữ đám mây."); }
            stream = new OwnedReadStream(stream, reader as IDisposable);
        }
        else
        {
            IStorageService? storageService = null;
            try
            {
                storageService = storageFactory.CreateService(provider);
                stream = await storageService.DownloadFileAsync(content.ObjectKey, ct);
                stream = new OwnedReadStream(stream, storageService as IDisposable);
            }
            catch
            {
                (storageService as IDisposable)?.Dispose();
                return Result<DownloadFileResult>.Failure("Không thể tải phiên bản tệp tin từ kho lưu trữ đám mây.");
            }
        }

        return Result<DownloadFileResult>.Success(new DownloadFileResult(stream, fileName, content.ContentType));
    }
}
