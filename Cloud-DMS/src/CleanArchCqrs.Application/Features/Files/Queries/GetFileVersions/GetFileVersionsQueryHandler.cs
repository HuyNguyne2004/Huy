using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetFileVersions;

/// <summary>
///  Xem các version của file 
/// </summary>
/// <param name="db"></param>
/// <param name="contextResolver"></param>
/// <param name="access"></param>
public class GetFileVersionsQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver contextResolver,
    IFileAccessService access)
    : IRequestHandler<GetFileVersionsQuery, Result<List<FileVersionDto>>>
{
    public async Task<Result<List<FileVersionDto>>> Handle(GetFileVersionsQuery request, CancellationToken ct)
    {
        var context = await contextResolver.ResolveContextAsync(ct);

        var grant = await access.CheckAsync(context, request.FileId, PermissionNames.FileRead, ct);
        if (grant is null)
        {
            // Fallback: cho phép tệp lớn vượt ngưỡng quét mã độc (TooLargeToScan)
            grant = await access.CheckUnscannedDownloadAsync(context, request.FileId, ct);
        }

        var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == request.FileId && f.TenantId == context.TenantId && !f.IsDeleted, ct);

        if (file is null)
            return Result<List<FileVersionDto>>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");

        bool isOwner = (file.OwnerId == context.Actor.UserId);

        if (grant is null && !isOwner)
            return Result<List<FileVersionDto>>.Failure("Bạn không có quyền xem thông tin tệp tin này.");

        var versions = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.FileId == file.Id && v.TenantId == context.TenantId)
            .OrderByDescending(v => v.DocumentVersion)
            .Take(50)
            .ToListAsync(ct);

        // Nếu mà không chưa có FileVersion thì hiển thị file hiện tại 
        if (versions.Count == 0)
        {
            var fallbackDto = new FileVersionDto(
                Id: Guid.NewGuid(),
                FileId: file.Id,
                DocumentVersion: file.DocumentVersion,
                Hash: file.Hash ?? string.Empty,
                ProviderId: file.StorageProviderId ?? Guid.Empty,
                ContentType: file.ContentType,
                SizeBytes: file.SizeBytes,
                PhysicalStorageDeletedAt: null,
                CreatedAt: file.CreatedAt,
                CanRollback: false,
                IsOwner: isOwner,
                IsCurrentVersion: true
            );
            return Result<List<FileVersionDto>>.Success(new List<FileVersionDto> { fallbackDto });
        }

        var dtos = versions.Select(v => new FileVersionDto(
            Id: v.Id,
            FileId: v.FileId,
            DocumentVersion: v.DocumentVersion,
            Hash: v.Hash,
            ProviderId: v.ProviderId,
            ContentType: v.ContentType,
            SizeBytes: v.SizeBytes,
            PhysicalStorageDeletedAt: v.PhysicalStorageDeletedAt,
            CreatedAt: v.CreatedAt,
            CanRollback: isOwner && (v.DocumentVersion != file.DocumentVersion) && (v.PhysicalStorageDeletedAt == null),
            IsOwner: isOwner,
            IsCurrentVersion: (v.DocumentVersion == file.DocumentVersion)
        )).ToList();

        return Result<List<FileVersionDto>>.Success(dtos);
    }
}
