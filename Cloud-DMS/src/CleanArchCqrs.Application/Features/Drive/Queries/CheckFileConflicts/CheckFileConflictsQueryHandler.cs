using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Queries.CheckFileConflicts;

public sealed class CheckFileConflictsQueryHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService)
    : IRequestHandler<CheckFileConflictsQuery, Result<CheckFileConflictsResultDto>>
{
    public async Task<Result<CheckFileConflictsResultDto>> Handle(
        CheckFileConflictsQuery request,
        CancellationToken cancellationToken)
    {
        if (request.FileNames is null || request.FileNames.Count == 0)
            return Result.Success(new CheckFileConflictsResultDto(Array.Empty<FileConflictItemDto>()));

        DriveRef driveRef;
        try
        {
            if (request.FolderId.HasValue)
            {
                var folder = await db.Folders.AsNoTracking()
                    .FirstOrDefaultAsync(f => f.Id == request.FolderId.Value && !f.IsDeleted, cancellationToken);
                if (folder is null)
                    return Result.Failure<CheckFileConflictsResultDto>("Thư mục đích không tồn tại.");

                driveRef = await driveAccessService.EnsureCanManageAsync(
                    folder.DriveKind, folder.DriveOwnerId, cancellationToken);
            }
            else
            {
                driveRef = await driveAccessService.ResolveAsync(
                    request.Drive, request.DepartmentId, cancellationToken);
            }
        }
        catch (DriveAccessDeniedException ex)
        {
            return Result.Failure<CheckFileConflictsResultDto>(ex.Message);
        }

        var siblings = await db.FileEntries.AsNoTracking()
            .Where(f => !f.IsDeleted
                        && f.TenantId == driveRef.TenantId
                        && f.DriveKind == driveRef.Kind
                        && f.DriveOwnerId == driveRef.OwnerId
                        && f.FolderId == request.FolderId)
            .OrderByDescending(f => f.UpdatedAt ?? f.CreatedAt)
            .Select(f => new
            {
                f.Id,
                f.Name,
                SizeBytes = f.OriginalSizeBytes ?? f.SizeBytes,
                UpdatedAt = f.UpdatedAt ?? f.CreatedAt,
                f.DocumentVersion
            })
            .ToListAsync(cancellationToken);

        var byNormalizedName = new Dictionary<string, (Guid Id, string Name, long SizeBytes, DateTime UpdatedAt, long DocumentVersion)>(
            StringComparer.OrdinalIgnoreCase);
        var reservedNames = new List<string>(siblings.Count + request.FileNames.Count);

        foreach (var item in siblings)
        {
            var key = FileNameRules.NormalizeAndSanitize(item.Name);
            reservedNames.Add(key);
            byNormalizedName.TryAdd(key, (item.Id, item.Name, item.SizeBytes, item.UpdatedAt, item.DocumentVersion));
        }

        var conflicts = new List<FileConflictItemDto>();
        foreach (var rawFileName in request.FileNames)
        {
            if (string.IsNullOrWhiteSpace(rawFileName))
                continue;

            var normalized = FileNameRules.NormalizeAndSanitize(rawFileName);
            if (byNormalizedName.TryGetValue(normalized, out var existing))
            {
                var suggested = FileNameRules.AutoRenameCandidate(normalized, reservedNames);
                reservedNames.Add(suggested);
                conflicts.Add(new FileConflictItemDto(
                    OriginalFileName: rawFileName,
                    ExistingFileId: existing.Id,
                    ExistingFileName: existing.Name,
                    SizeBytes: existing.SizeBytes,
                    UpdatedAt: existing.UpdatedAt,
                    DocumentVersion: existing.DocumentVersion,
                    SuggestedKeepBothName: suggested));
            }
            else
            {
                reservedNames.Add(normalized);
            }
        }

        return Result.Success(new CheckFileConflictsResultDto(conflicts));
    }
}
