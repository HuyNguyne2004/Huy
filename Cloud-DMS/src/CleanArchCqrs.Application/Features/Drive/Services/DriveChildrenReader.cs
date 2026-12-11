using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Shared helper for reading drive children (folders + files + breadcrumb) given an already-resolved DriveRef.
/// </summary>
public sealed class DriveChildrenReader(IApplicationDbContext db, ICurrentUserService? currentUserService = null)
{
    public async Task<Result<DriveChildrenDto>> ReadAsync(DriveRef drive, Guid? folderId, CancellationToken ct)
    {
        // Validate folderId if given
        if (folderId.HasValue)
        {
            var folder = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == folderId.Value, ct);

            if (folder is null || folder.IsDeleted)
                return Result.Failure<DriveChildrenDto>("Thư mục không tồn tại.");

            if (folder.DriveKind != drive.Kind || folder.DriveOwnerId != drive.OwnerId)
                return Result.Failure<DriveChildrenDto>("Thư mục không thuộc Drive này.");

            // Bảo mật thư mục bàn giao trong Kho chung:
            if (drive.Kind == DriveKind.DepartmentShared && currentUserService?.UserId.HasValue == true)
            {
                var currentUserId = currentUserService.UserId.Value;
                var isDeptAdmin = await db.UserRoles.AsNoTracking().AnyAsync(ur =>
                    ur.UserId == currentUserId && ur.Role.Name == "DepartmentAdmin", ct);

                if (!isDeptAdmin)
                {
                    Guid? checkId = folder.Id;
                    var visited = new HashSet<Guid>();
                    while (checkId.HasValue && visited.Add(checkId.Value))
                    {
                        var node = await db.Folders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == checkId.Value, ct);
                        if (node is null) break;
                        if (node.IsPendingHandover)
                        {
                            var hasGrant = await db.ResourceGrants.AsNoTracking().AnyAsync(g =>
                                g.TenantId == drive.TenantId && g.ResourceKind == ResourceKind.Folder && g.ResourceId == node.Id && g.PrincipalId == currentUserId, ct);
                            if (!hasGrant)
                            {
                                return Result.Failure<DriveChildrenDto>("Bạn không có quyền truy cập thư mục bàn giao này.");
                            }
                            break;
                        }
                        checkId = node.ParentFolderId;
                    }
                }
            }
        }

        // Get child folders (non-deleted, sorted by name)
        var childFoldersQuery = db.Folders.AsNoTracking()
            .Where(f => !f.IsDeleted
                        && f.DriveKind == drive.Kind
                        && f.DriveOwnerId == drive.OwnerId
                        && f.TenantId == drive.TenantId);

        // @ears EARS-28: dữ liệu nhận biết thư mục bàn giao.
        // - myHandoverGrantFolderIds: các thư mục mà NGƯỜI XEM (không phải quản lý) là người tiếp nhận.
        // - recipientNamesByFolder: tên người tiếp nhận, chỉ nạp cho người xem là quản lý.
        var myHandoverGrantFolderIds = new HashSet<Guid>();
        var recipientNamesByFolder = new Dictionary<Guid, string>();

        // @ears EARS-25: Quản lý Kho chung (DepartmentAdmin cùng phòng hoặc TenantAdmin quản lý tạm)
        // được miễn khóa ghi trong thư mục bàn giao → không bị coi là chỉ đọc, thấy toàn bộ thư mục
        // và tên người tiếp nhận. Logic khớp HandoverLockGuard.IsManagementBypassAsync.
        var isDeptSharedManager = false;

        // Bảo mật Kho chung: Nhân viên thường không được thấy các thư mục bàn giao nếu không có ResourceGrant
        if (drive.Kind == DriveKind.DepartmentShared && currentUserService?.UserId.HasValue == true)
        {
            var currentUserId = currentUserService.UserId.Value;
            var viewer = await db.Users.AsNoTracking()
                .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync(u => u.Id == currentUserId, ct);
            if (viewer is not null)
            {
                if (viewer.UserRoles.Any(ur => ur.Role.Name == "DepartmentAdmin") && viewer.DepartmentId == drive.OwnerId)
                {
                    isDeptSharedManager = true;
                }
            }

            if (!isDeptSharedManager)
            {
                var grantedFolderIds = await db.ResourceGrants.AsNoTracking()
                    .Where(g => g.TenantId == drive.TenantId
                                && g.ResourceKind == ResourceKind.Folder
                                && g.PrincipalId == currentUserId)
                    .Select(g => g.ResourceId)
                    .ToListAsync(ct);

                myHandoverGrantFolderIds = grantedFolderIds.ToHashSet();

                childFoldersQuery = childFoldersQuery.Where(f =>
                    !f.IsPendingHandover || grantedFolderIds.Contains(f.Id));
            }
            else
            {
                // @ears EARS-28: quản lý thấy tên người tiếp nhận. Nạp một lần các grant Viewer
                // trên các thư mục bàn giao đang pending của drive này (không N+1 theo thư mục).
                var pendingFolderIds = db.Folders.AsNoTracking()
                    .Where(f => !f.IsDeleted
                                && f.DriveKind == drive.Kind
                                && f.DriveOwnerId == drive.OwnerId
                                && f.TenantId == drive.TenantId
                                && f.IsPendingHandover)
                    .Select(f => f.Id);

                var grantRows = await db.ResourceGrants.AsNoTracking()
                    .Where(g => g.TenantId == drive.TenantId
                                && g.ResourceKind == ResourceKind.Folder
                                && g.Role == ResourceRole.Viewer
                                && g.PrincipalKind == PrincipalKind.User
                                && pendingFolderIds.Contains(g.ResourceId))
                    .Join(db.Users, g => g.PrincipalId, u => u.Id,
                        (g, u) => new { g.ResourceId, u.FirstName, u.LastName })
                    .ToListAsync(ct);

                recipientNamesByFolder = grantRows
                    .GroupBy(x => x.ResourceId)
                    .ToDictionary(
                        gr => gr.Key,
                        gr => string.Join(", ", gr.Select(x => $"{x.FirstName} {x.LastName}".Trim())));
            }
        }

        if (folderId.HasValue)
            childFoldersQuery = childFoldersQuery.Where(f => f.ParentFolderId == folderId);
        else
            childFoldersQuery = childFoldersQuery.Where(f => f.ParentFolderId == null);

        var childFolders = await childFoldersQuery
            .OrderBy(f => f.Name)
            .Select(f => new FolderDto(f.Id, f.Name, f.ParentFolderId, f.DriveKind, f.DriveOwnerId, f.CreatedAt)
            {
                IsPendingHandover = f.IsPendingHandover
            })
            .ToListAsync(ct);

        // @ears EARS-28: gán thông tin nhận biết (in-memory, không thêm truy vấn theo từng thư mục).
        if (drive.Kind == DriveKind.DepartmentShared
            && (myHandoverGrantFolderIds.Count > 0 || recipientNamesByFolder.Count > 0))
        {
            childFolders = childFolders
                .Select(f =>
                {
                    if (!f.IsPendingHandover) return f;
                    if (recipientNamesByFolder.TryGetValue(f.Id, out var name))
                        return f with { HandoverRecipientName = name };
                    if (myHandoverGrantFolderIds.Contains(f.Id))
                        return f with { IsHandoverRecipient = true };
                    return f;
                })
                .ToList();
        }

        // Get files in current folder (non-deleted, sorted by CreatedAt desc)
        var filesQuery = db.FileEntries.AsNoTracking()
            .Where(f => !f.IsDeleted
                        && f.DriveKind == drive.Kind
                        && f.DriveOwnerId == drive.OwnerId
                        && f.TenantId == drive.TenantId);

        if (folderId.HasValue)
            filesQuery = filesQuery.Where(f => f.FolderId == folderId);
        else
            filesQuery = filesQuery.Where(f => f.FolderId == null);

        List<DriveFileDto> files;
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            // For DepartmentShared, join with Users for AuthorName
            var rawFiles = await filesQuery
                .OrderByDescending(f => f.CreatedAt)
                .Join(db.Users, f => f.OwnerId, u => u.Id,
                    (f, u) => new { f, AuthorName = u.FirstName + " " + u.LastName })
                .ToListAsync(ct);

            var deptFileIds = rawFiles.Select(x => x.f.Id).ToList();
            var deptScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => deptFileIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            files = rawFiles.Select(x =>
            {
                var status = deptScanStatuses
                    .Where(v => v.FileId == x.f.Id && v.DocumentVersion == x.f.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(
                    x.f.Id, x.f.Name, x.f.SizeBytes, x.f.FolderId, x.f.DriveKind, x.f.DriveOwnerId,
                    x.f.CreatedAt, x.f.ArchiveKind, x.f.OriginalSizeBytes)
                {
                    AuthorName = x.AuthorName.Trim(),
                    ScanStatus = status,
                    ExpiresAt = x.f.ExpiresAt
                };
            }).ToList();

        }
        else if (drive.Kind == DriveKind.Personal)
        {
            var rawFiles = await filesQuery
                .OrderByDescending(f => f.CreatedAt)
                .ToListAsync(ct);

            // Check which files have been shared to a department
            var fileIds = rawFiles.Select(f => f.Id).ToList();

            var personalScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => fileIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            files = rawFiles.Select(f =>
            {
                var status = personalScanStatuses
                    .Where(v => v.FileId == f.Id && v.DocumentVersion == f.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(
                    f.Id, f.Name, f.SizeBytes, f.FolderId, f.DriveKind, f.DriveOwnerId,
                    f.CreatedAt, f.ArchiveKind, f.OriginalSizeBytes)
                {
                    ScanStatus = status,
                    ExpiresAt = f.ExpiresAt
                };
            }).ToList();
        }
        else
        {
            var otherRawFiles = await filesQuery
                .OrderByDescending(f => f.CreatedAt)
                .ToListAsync(ct);

            var otherFileIds = otherRawFiles.Select(f => f.Id).ToList();
            var otherScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => otherFileIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            files = otherRawFiles.Select(f =>
            {
                var status = otherScanStatuses
                    .Where(v => v.FileId == f.Id && v.DocumentVersion == f.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(f.Id, f.Name, f.SizeBytes, f.FolderId, f.DriveKind, f.DriveOwnerId,
                    f.CreatedAt, f.ArchiveKind, f.OriginalSizeBytes) { ScanStatus = status, ExpiresAt = f.ExpiresAt };
            }).ToList();
        }

        // Batch load metadata for all files in this drive view
        var allFileIds = files.Select(f => f.Id).Distinct().ToList();
        if (allFileIds.Count > 0)
        {
            var metadatas = await db.FileMetadatas.AsNoTracking()
                .Where(m => allFileIds.Contains(m.FileEntryId))
                .ToListAsync(ct);
            var metadataDict = metadatas.ToDictionary(m => m.FileEntryId);

            files = files.Select(f => f with
            {
                Metadata = metadataDict.TryGetValue(f.Id, out var meta)
                    ? new FileMetadataDto(
                        meta.Id,
                        meta.FileEntryId,
                        meta.Author,
                        meta.Title,
                        meta.OtherTitle,
                        meta.IssueYear,
                        meta.IssueMonth,
                        meta.IssueDay,
                        meta.Keywords,
                        meta.Abstract,
                        meta.Description,
                        meta.CreatedAt,
                        meta.UpdatedAt)
                    : null
            }).ToList();
        }

        // Build breadcrumb (from root to current folder)
        var breadcrumb = new List<BreadcrumbItemDto>();
        var isReadOnly = false;
        if (folderId.HasValue)
        {
            var allFolders = await db.Folders.AsNoTracking()
                .Where(f => f.TenantId == drive.TenantId && f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId)
                .Select(f => new { f.Id, f.Name, f.ParentFolderId, f.IsPendingHandover })
                .ToListAsync(ct);

            var lookup = allFolders.ToDictionary(f => f.Id, f => f);
            var path = new List<BreadcrumbItemDto>();
            var current = folderId.Value;
            while (true)
            {
                if (!lookup.TryGetValue(current, out var node)) break;
                // @ears EARS-25: quản lý Kho chung không bị chỉ đọc trong thư mục bàn giao.
                if (node.IsPendingHandover && !isDeptSharedManager) isReadOnly = true;
                path.Add(new BreadcrumbItemDto(node.Id, node.Name));
                if (!node.ParentFolderId.HasValue) break;
                current = node.ParentFolderId.Value;
            }
            path.Reverse();
            breadcrumb = path;
        }

        return Result.Success(new DriveChildrenDto(childFolders, files, breadcrumb) { IsReadOnly = isReadOnly });
    }
}
