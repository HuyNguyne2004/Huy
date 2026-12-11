using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetSharedByMeFiles;

public record GetSharedByMeFilesQuery : IRequest<Result<SharedByMeFileListDto>>, ISensitiveReadRequest
{
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
    public string? FileType { get; init; }
    public string? RecipientEmail { get; init; }
    public string? SortBy { get; init; } = "date";
    public string? SortDirection { get; init; } = "desc";
}

public class GetSharedByMeFilesQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver resolver)
    : IRequestHandler<GetSharedByMeFilesQuery, Result<SharedByMeFileListDto>>
{
    public async Task<Result<SharedByMeFileListDto>> Handle(GetSharedByMeFilesQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue
            || request.SearchTerm?.Length > 1000)
        {
            return Result<SharedByMeFileListDto>.Failure("INVALID_LIST_REQUEST");
        }

        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<SharedByMeFileListDto>.Failure(FileSharingPolicy.TenantAdminExcluded);

        var actorId = context.Actor.UserId;
        var tenantId = context.TenantId;
        var nowUtc = DateTime.UtcNow;

        var nowOffset = DateTimeOffset.UtcNow;
        var eligibleUsers = db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == tenantId && u.IsActive && u.Id != actorId
                && !db.UserRoles.IgnoreQueryFilters().Any(r => r.UserId == u.Id && r.Role.Name == "TenantAdmin"));
        var teams = db.Teams.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenantId);
        var activeGrants = db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.TenantId == tenantId && (!g.ExpiresAt.HasValue || g.ExpiresAt > nowOffset)
                && (g.Role == ResourceRole.Viewer || g.Role == ResourceRole.Editor || g.Role == ResourceRole.Owner)
                && (g.PrincipalKind == PrincipalKind.User && eligibleUsers.Any(u => u.Id == g.PrincipalId)
                    || g.PrincipalKind == PrincipalKind.Team && teams.Any(t => t.Id == g.PrincipalId)));

        // Legacy user shares and modern grants are both discoverable.
        var activeSharesQuery = db.FileShares.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.CanRead && (!s.ExpiresAt.HasValue || s.ExpiresAt > nowUtc)
                && eligibleUsers.Any(u => u.Id == s.SharedWithUserId));

        // File IDs that have at least one active direct share
        var sharedFileIds = activeSharesQuery
            .Select(s => s.FileEntryId)
            .Concat(activeGrants.Where(g => g.ResourceKind == ResourceKind.File).Select(g => g.ResourceId)).Distinct();

        var scope = db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Include(f => f.Metadata)
            .Include(f => f.Department)
            .Include(f => f.StorageProvider)
            .Where(f => f.TenantId == tenantId
                && !f.IsDeleted
                && !f.IsStoragePending
                && f.Lifecycle == FileLifecycle.Active
                && f.OwnerId == actorId
                && sharedFileIds.Contains(f.Id));

        var folderScope = db.Folders.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == tenantId && !f.IsDeleted && f.DriveKind == DriveKind.Personal
                && f.DriveOwnerId == actorId && activeGrants.Any(g => g.ResourceKind == ResourceKind.Folder && g.ResourceId == f.Id));

        // SearchTerm: by file name or metadata title
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            folderScope = folderScope.Where(f => EF.Functions.Like(f.Name, pattern, "\\"));
            scope = scope.Where(f => EF.Functions.Like(f.Name, pattern, "\\")
                || (f.Metadata != null && EF.Functions.Like(f.Metadata.Title, pattern, "\\")));
        }

        // RecipientEmail filter: shared with a specific user email
        if (!string.IsNullOrWhiteSpace(request.RecipientEmail))
        {
            var emailPattern = "%" + request.RecipientEmail.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var matchingFileIds = from s in activeSharesQuery
                                  join u in db.Users.IgnoreQueryFilters().AsNoTracking() on s.SharedWithUserId equals u.Id
                                  where u.TenantId == tenantId && EF.Functions.Like(u.Email, emailPattern, "\\")
                                  select s.FileEntryId;
            var matchingGrants = activeGrants.Where(g => g.PrincipalKind == PrincipalKind.User
                && eligibleUsers.Any(u => u.Id == g.PrincipalId && EF.Functions.Like(u.Email, emailPattern, "\\")));
            scope = scope.Where(f => matchingFileIds.Contains(f.Id)
                || matchingGrants.Any(g => g.ResourceKind == ResourceKind.File && g.ResourceId == f.Id));
            folderScope = folderScope.Where(f => matchingGrants.Any(g => g.ResourceKind == ResourceKind.Folder && g.ResourceId == f.Id));
        }

        // FileType filter
        if (!string.IsNullOrWhiteSpace(request.FileType))
        {
            var ft = request.FileType.Trim().ToLowerInvariant();
            if (ft is not ("all" or "folder")) folderScope = folderScope.Where(f => false);
            if (ft is "folder") scope = scope.Where(f => false);
            else if (ft is "pdf")
            {
                scope = scope.Where(f => f.ContentType.Contains("pdf") || f.Name.EndsWith(".pdf"));
            }
            else if (ft is "docx" or "doc" or "word")
            {
                scope = scope.Where(f => f.ContentType.Contains("word") || f.Name.EndsWith(".docx") || f.Name.EndsWith(".doc"));
            }
            else if (ft is "sheet" or "excel" or "xlsx" or "xls" or "csv")
            {
                scope = scope.Where(f => f.ContentType.Contains("sheet") || f.ContentType.Contains("excel") || f.ContentType.Contains("csv")
                    || f.Name.EndsWith(".xlsx") || f.Name.EndsWith(".xls") || f.Name.EndsWith(".csv"));
            }
            else if (ft is "slide" or "powerpoint" or "pptx" or "ppt")
            {
                scope = scope.Where(f => f.ContentType.Contains("presentation") || f.ContentType.Contains("powerpoint")
                    || f.Name.EndsWith(".pptx") || f.Name.EndsWith(".ppt"));
            }
            else if (ft is "image")
            {
                scope = scope.Where(f => f.ContentType.StartsWith("image/")
                    || f.Name.EndsWith(".jpg") || f.Name.EndsWith(".jpeg") || f.Name.EndsWith(".png") || f.Name.EndsWith(".webp") || f.Name.EndsWith(".gif") || f.Name.EndsWith(".svg"));
            }
            else if (ft is "archive" or "zip" or "rar" or "7z")
            {
                scope = scope.Where(f => f.ContentType.Contains("zip") || f.ContentType.Contains("archive") || f.ContentType.Contains("tar") || f.ContentType.Contains("compressed")
                    || f.Name.EndsWith(".zip") || f.Name.EndsWith(".rar") || f.Name.EndsWith(".7z") || f.Name.EndsWith(".tar.gz"));
            }
            else if (ft is not "all")
            {
                scope = scope.Where(f => f.ContentType.Contains(ft) || f.Name.EndsWith("." + ft));
            }
        }

        // Merge lightweight keys in SQL before pagination; hydrate only the selected page.
        var candidates = scope.Select(f => new { f.Id, f.Name, f.SizeBytes, f.CreatedAt, ResourceType = "file" })
            .Concat(folderScope.Select(f => new { f.Id, f.Name, SizeBytes = 0L, f.CreatedAt, ResourceType = "folder" }));
        var totalCount = await candidates.CountAsync(ct);
        var asc = string.Equals(request.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var ordered = request.SortBy?.Trim().ToLowerInvariant() switch
        {
            "name" => asc ? candidates.OrderBy(f => f.Name) : candidates.OrderByDescending(f => f.Name),
            "size" => asc ? candidates.OrderBy(f => f.SizeBytes) : candidates.OrderByDescending(f => f.SizeBytes),
            _ => asc ? candidates.OrderBy(f => f.CreatedAt) : candidates.OrderByDescending(f => f.CreatedAt)
        };
        var rows = await ordered.ThenBy(f => f.ResourceType).ThenBy(f => f.Id)
            .Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize + 1).ToListAsync(ct);
        var hasMore = rows.Count > request.PageSize;
        var page = rows.Take(request.PageSize).ToList();
        var fileIds = page.Where(r => r.ResourceType == "file").Select(r => r.Id).ToArray();
        var folderIds = page.Where(r => r.ResourceType == "folder").Select(r => r.Id).ToArray();
        var files = await scope.Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var folders = await folderScope.Where(f => folderIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var grants = await activeGrants.Where(g => g.ResourceKind == ResourceKind.File && fileIds.Contains(g.ResourceId)
            || g.ResourceKind == ResourceKind.Folder && folderIds.Contains(g.ResourceId)).ToListAsync(ct);
        var legacy = await activeSharesQuery.Where(s => fileIds.Contains(s.FileEntryId)).ToListAsync(ct);
        var userIds = grants.Where(g => g.PrincipalKind == PrincipalKind.User).Select(g => g.PrincipalId)
            .Concat(legacy.Select(s => s.SharedWithUserId)).Distinct().ToArray();
        var teamIds = grants.Where(g => g.PrincipalKind == PrincipalKind.Team).Select(g => g.PrincipalId).Distinct().ToArray();
        var users = await eligibleUsers.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var teamNames = await teams.Where(t => teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var items = new List<SharedByMeFileItemDto>();
        foreach (var row in page)
        {
            var kind = row.ResourceType == "folder" ? ResourceKind.Folder : ResourceKind.File;
            var recipients = new Dictionary<(PrincipalKind, Guid), SharedByMeRecipientDto>();
            if (kind == ResourceKind.File)
                foreach (var share in legacy.Where(s => s.FileEntryId == row.Id))
                {
                    if (!users.TryGetValue(share.SharedWithUserId, out var user)) continue;
                    recipients[(PrincipalKind.User, user.Id)] = new(user.Id,
                        string.IsNullOrWhiteSpace(user.FirstName + user.LastName) ? user.Email : (user.FirstName + " " + user.LastName).Trim(),
                        user.Email, share.CanWrite ? "Editor" : "Viewer", share.ExpiresAt, share.CreatedAt);
                }
            // A modern grant is authoritative when the user also has a legacy row.
            foreach (var grant in grants.Where(g => g.ResourceKind == kind && g.ResourceId == row.Id))
            {
                string name, email;
                if (grant.PrincipalKind == PrincipalKind.User)
                {
                    if (!users.TryGetValue(grant.PrincipalId, out var user)) continue;
                    name = string.IsNullOrWhiteSpace(user.FirstName + user.LastName) ? user.Email : (user.FirstName + " " + user.LastName).Trim();
                    email = user.Email;
                }
                else
                {
                    if (!teamNames.TryGetValue(grant.PrincipalId, out var teamName)) continue;
                    name = teamName; email = "";
                }
                recipients[(grant.PrincipalKind, grant.PrincipalId)] = new(grant.PrincipalId, name, email,
                    grant.Role.ToString(), grant.ExpiresAt?.UtcDateTime, grant.CreatedAt, grant.PrincipalKind.ToString());
            }
            var list = recipients.Values.OrderByDescending(r => r.SharedAt).ThenBy(r => r.RecipientId).ToList();
            if (kind == ResourceKind.File && files.TryGetValue(row.Id, out var file))
                items.Add(new(file.Id, tenantId, file.Name, file.ContentType, file.SizeBytes, file.ScanStatus ?? "Clean",
                    file.StorageProviderId, file.StorageProvider?.Name, file.DepartmentId, file.Department?.Name,
                    file.CreatedAt, file.UpdatedAt, file.ArchiveKind, file.OriginalSizeBytes, file.Metadata?.Title,
                    file.Metadata?.Author, list.Count, list.Count > 0 ? list.Max(r => r.SharedAt) : file.CreatedAt, list));
            else if (kind == ResourceKind.Folder && folders.TryGetValue(row.Id, out var folder))
                items.Add(new(folder.Id, tenantId, folder.Name, "inode/directory", 0, "", null, null,
                    folder.DepartmentId, null, folder.CreatedAt, folder.UpdatedAt, null, null, null, null,
                    list.Count, list.Count > 0 ? list.Max(r => r.SharedAt) : folder.CreatedAt, list, "folder"));
        }
        return Result<SharedByMeFileListDto>.Success(new(items, totalCount, request.PageNumber, request.PageSize, hasMore));
    }
}
