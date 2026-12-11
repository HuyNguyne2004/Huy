using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentStorageReport;

public record GetDepartmentStorageReportQuery(Guid DepartmentId, int PageNumber = 1, int PageSize = 20,
    string? SearchTerm = null, Guid? OwnerId = null, string Category = "all", string SortOrder = "newest")
    : IRequest<Result<DepartmentStorageReportDto>>;

public record ReportOptionDto(Guid Id, string Name);
public record DepartmentReportSummaryDto(long QuotaBytes, long UsedBytes, long AvailableBytes,
    double UsagePercentage, int ActiveFileCount, long ActiveFileBytes, List<ReportOptionDto> Providers);
public record DepartmentStorageReportDto(DepartmentReportSummaryDto Summary, List<FileEntryDto> Files,
    int TotalCount, int PageNumber, int PageSize, bool HasMore,
    Dictionary<string, int> CategoryCounts, List<ReportOptionDto> Uploaders);

public class GetDepartmentStorageReportQueryHandler(IApplicationDbContext db, ICurrentUserService actor)
    : IRequestHandler<GetDepartmentStorageReportQuery, Result<DepartmentStorageReportDto>>
{
    public async Task<Result<DepartmentStorageReportDto>> Handle(GetDepartmentStorageReportQuery request, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || !actor.UserId.HasValue || actor.Role != "DepartmentAdmin"
            || actor.DepartmentId != request.DepartmentId || !actor.TenantId.HasValue)
            return Result<DepartmentStorageReportDto>.Failure("REPORT_ACCESS_DENIED");
        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue || request.SearchTerm?.Length > 1000
            || request.Category is not ("all" or "docs" or "media" or "data" or "archive")
            || request.SortOrder is not ("newest" or "oldest" or "size_desc" or "size_asc"))
            return Result<DepartmentStorageReportDto>.Failure("INVALID_REPORT_REQUEST");

        var department = await db.Departments.AsNoTracking()
            .Where(d => d.Id == request.DepartmentId && d.TenantId == actor.TenantId && d.IsActive && d.Tenant.IsActive)
            .SingleOrDefaultAsync(ct);
        var permitted = await db.Users.AsNoTracking().AnyAsync(u => u.Id == actor.UserId && u.IsActive
            && u.TenantId == actor.TenantId && u.DepartmentId == request.DepartmentId
            && u.UserRoles.Any(r => r.Role.Name == "DepartmentAdmin"), ct);
        if (department is null || !permitted)
            return Result<DepartmentStorageReportDto>.Failure("REPORT_ACCESS_DENIED");

        // Ownership, not the uploader's current membership, determines department attribution.
        // A ZIP package is one active FileEntry; archive members/versions/folders are not counted again.
        var allFiles = db.FileEntries.AsNoTracking().Where(f => f.TenantId == department.TenantId
            && !f.IsDeleted && !f.IsStoragePending && f.Lifecycle == FileLifecycle.Active
            && ((f.DriveKind == DriveKind.DepartmentShared && f.DriveOwnerId == department.Id)
                || (f.DriveKind == DriveKind.Personal && (f.OwningDepartmentId ?? f.DepartmentId) == department.Id)));
        var activeCount = await allFiles.CountAsync(ct);
        var activeBytes = await allFiles.SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;
        var providerIds = allFiles.Where(f => f.StorageProviderId.HasValue).Select(f => f.StorageProviderId!.Value)
            .Union(db.QuotaAllocations.Where(a => a.TenantId == department.TenantId
                && a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == department.Id && a.GrantedBytes > 0)
                .Select(a => a.StorageProviderId));
        var providers = await db.StorageProviders.AsNoTracking().Where(p => providerIds.Contains(p.Id))
            .OrderBy(p => p.Name).ThenBy(p => p.Id).Select(p => new ReportOptionDto(p.Id, p.Name)).ToListAsync(ct);
        var summary = new DepartmentReportSummaryDto(department.QuotaBytes, department.UsedBytes,
            Math.Max(0, department.QuotaBytes - department.UsedBytes),
            department.QuotaBytes > 0 ? Math.Round((double)department.UsedBytes / department.QuotaBytes * 100, 2) : 0,
            activeCount, activeBytes, providers);

        // Preserve the existing department-list scope: shared store and the caller's own files.
        // Department-wide aggregates never grant access to another employee's private metadata/content.
        var accessible = allFiles.Where(f => f.DriveKind == DriveKind.DepartmentShared
            || f.DriveKind == DriveKind.Personal && f.DriveOwnerId == actor.UserId);
        var uploaders = await accessible.Select(f => new { f.OwnerId, f.Owner.FirstName, f.Owner.LastName, f.Owner.Email })
            .Distinct().OrderBy(u => u.FirstName).ThenBy(u => u.OwnerId)
            .Select(u => new ReportOptionDto(u.OwnerId, u.FirstName != "" ? u.FirstName + " " + u.LastName : u.Email))
            .ToListAsync(ct);
        if (request.OwnerId.HasValue) accessible = accessible.Where(f => f.OwnerId == request.OwnerId.Value);
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            accessible = accessible.Where(f => EF.Functions.Like(f.Name, pattern, "\\")
                || f.Metadata != null && (EF.Functions.Like(f.Metadata.Title, pattern, "\\")
                    || EF.Functions.Like(f.Metadata.Author, pattern, "\\")
                    || f.Metadata.Keywords != null && EF.Functions.Like(f.Metadata.Keywords, pattern, "\\")
                    || f.Metadata.OtherTitle != null && EF.Functions.Like(f.Metadata.OtherTitle, pattern, "\\")
                    || f.Metadata.Abstract != null && EF.Functions.Like(f.Metadata.Abstract, pattern, "\\")
                    || f.Metadata.Description != null && EF.Functions.Like(f.Metadata.Description, pattern, "\\")));
        }
        var categorized = accessible.Select(f => new
        {
            File = f,
            Category = f.ArchiveKind == "folder" || f.ArchiveKind == "batch" ? "archive"
                : f.ContentType.ToLower().Contains("pdf") || f.ContentType.ToLower().Contains("word") || f.ContentType.ToLower().Contains("text")
                    || f.Name.ToLower().EndsWith(".pdf") || f.Name.ToLower().EndsWith(".doc") || f.Name.ToLower().EndsWith(".docx")
                    || f.Name.ToLower().EndsWith(".txt") || f.Name.ToLower().EndsWith(".rtf") || f.Name.ToLower().EndsWith(".odt") ? "docs"
                : f.ContentType.ToLower().Contains("image") || f.ContentType.ToLower().Contains("video") || f.ContentType.ToLower().Contains("audio")
                    || f.Name.ToLower().EndsWith(".png") || f.Name.ToLower().EndsWith(".jpg") || f.Name.ToLower().EndsWith(".jpeg")
                    || f.Name.ToLower().EndsWith(".gif") || f.Name.ToLower().EndsWith(".svg") || f.Name.ToLower().EndsWith(".webp")
                    || f.Name.ToLower().EndsWith(".mp4") || f.Name.ToLower().EndsWith(".mov") || f.Name.ToLower().EndsWith(".avi") || f.Name.ToLower().EndsWith(".mp3") ? "media"
                : f.ContentType.ToLower().Contains("excel") || f.ContentType.ToLower().Contains("spreadsheet") || f.ContentType.ToLower().Contains("csv")
                    || f.ContentType.ToLower().Contains("json") || f.ContentType.ToLower().Contains("sql")
                    || f.Name.ToLower().EndsWith(".xls") || f.Name.ToLower().EndsWith(".xlsx") || f.Name.ToLower().EndsWith(".csv")
                    || f.Name.ToLower().EndsWith(".json") || f.Name.ToLower().EndsWith(".sql") || f.Name.ToLower().EndsWith(".db") ? "data" : "archive"
        });
        var categoryCounts = await categorized.GroupBy(x => x.Category)
            .Select(g => new { Category = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Category, x => x.Count, ct);
        categoryCounts["all"] = categoryCounts.Values.Sum();
        if (request.Category != "all") categorized = categorized.Where(x => x.Category == request.Category);
        var totalCount = await categorized.CountAsync(ct);
        var ordered = request.SortOrder switch
        {
            "oldest" => categorized.OrderBy(x => x.File.CreatedAt).ThenBy(x => x.File.Id),
            "size_desc" => categorized.OrderByDescending(x => x.File.SizeBytes).ThenBy(x => x.File.Id),
            "size_asc" => categorized.OrderBy(x => x.File.SizeBytes).ThenBy(x => x.File.Id),
            _ => categorized.OrderByDescending(x => x.File.CreatedAt).ThenBy(x => x.File.Id)
        };
        var files = await ordered.Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize)
            .Select(x => new FileEntryDto(x.File.Id, x.File.TenantId, x.File.OwnerId,
                x.File.Owner.FirstName != "" ? x.File.Owner.FirstName + " " + x.File.Owner.LastName : x.File.Owner.Email,
                x.File.FolderId, x.File.Name, x.File.StorageKey, x.File.ContentType, x.File.SizeBytes, x.File.Hash,
                x.File.ScanStatus, x.File.StorageProviderId, x.File.StorageProvider != null ? x.File.StorageProvider.Name : null,
                null, x.File.CreatedAt, x.File.DepartmentId, department.Name, x.File.DriveKind.ToString(),
                x.File.ExpiresAt, x.File.ArchiveKind, x.File.OriginalSizeBytes, null)).ToListAsync(ct);
        return Result<DepartmentStorageReportDto>.Success(new(summary, files, totalCount,
            request.PageNumber, request.PageSize, (long)request.PageNumber * request.PageSize < totalCount, categoryCounts, uploaders));
    }
}
