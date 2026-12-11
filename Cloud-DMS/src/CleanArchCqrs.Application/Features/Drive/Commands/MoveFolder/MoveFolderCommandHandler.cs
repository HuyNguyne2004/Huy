using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.MoveFolder;

public sealed class MoveFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IPhysicalFirstMoveService physicalMoveService,
    IHandoverLockGuard lockGuard, IFolderStorageLifecycle storageLifecycle) : IRequestHandler<MoveFolderCommand, Result<FolderDto>>
{
    public async Task<Result<FolderDto>> Handle(MoveFolderCommand request, CancellationToken cancellationToken)
    {
        var folder = await db.Folders
            .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

        if (folder is null || folder.IsDeleted)
            return Result.Failure<FolderDto>("Thư mục không tồn tại.");

        var drive = await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);

        if (folder.TenantId != drive.TenantId) return Result.Failure<FolderDto>("MOVE_TENANT_MISMATCH");
        var sourceVersion = folder.AuthorizationVersion;
        // Guard handover lock: source folder
        try { await lockGuard.EnsureNotLockedAsync(folder.Id, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<FolderDto>(ex.Message); }

        long? destinationVersion = null;
        // Validate destination
        if (request.TargetParentFolderId.HasValue)
        {
            var target = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.TargetParentFolderId.Value, cancellationToken);

            if (target is null || target.IsDeleted)
                return Result.Failure<FolderDto>("Thư mục đích không tồn tại hoặc đã bị xoá.");

            // Must be same drive
            if (target.TenantId != folder.TenantId || target.DriveKind != folder.DriveKind || target.DriveOwnerId != folder.DriveOwnerId)
                return Result.Failure<FolderDto>("Không thể di chuyển thư mục sang Drive khác.");
            destinationVersion = target.AuthorizationVersion;

            // Cannot move into itself or a descendant
            if (target.Id == folder.Id || await IsDescendantAsync(db, folder.Id, target.Id, cancellationToken))
                return Result.Failure<FolderDto>("Không thể di chuyển thư mục vào chính nó hoặc thư mục con của nó.");

            // Guard handover lock: destination folder
            try { await lockGuard.EnsureNotLockedAsync(request.TargetParentFolderId, cancellationToken); }
            catch (BusinessRuleException ex) { return Result.Failure<FolderDto>(ex.Message); }
        }

        // Handle name clash at destination - auto-rename
        var siblingsQuery = db.Folders.AsNoTracking()
            .Where(f => f.Id != folder.Id
                        && !f.IsDeleted
                        && f.DriveKind == folder.DriveKind
                        && f.DriveOwnerId == folder.DriveOwnerId
                        && f.TenantId == folder.TenantId);

        if (request.TargetParentFolderId.HasValue)
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == request.TargetParentFolderId);
        else
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == null);

        var siblingNames = await siblingsQuery.Select(f => f.Name).ToListAsync(cancellationToken);
        var newName = FolderNameRules.NextFreeName(folder.Name, siblingNames);

        await storageLifecycle.EnsureAsync(folder.Id, cancellationToken);
        await physicalMoveService.ExecuteAsync(new(true, folder.Id, request.TargetParentFolderId, drive,
            sourceVersion, newName, request.RequestKey), async token =>
        {
            await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, token);
            await lockGuard.EnsureNotLockedAsync(folder.Id, token);
            await lockGuard.EnsureNotLockedAsync(request.TargetParentFolderId, token);
            var current = await db.Folders.AsNoTracking().SingleAsync(f => f.Id == folder.Id, token);
            if (current.IsDeleted || current.TenantId != drive.TenantId || current.DriveKind != drive.Kind
                || current.DriveOwnerId != drive.OwnerId || current.AuthorizationVersion != sourceVersion || current.ParentFolderId != folder.ParentFolderId)
                throw new BusinessRuleException("MOVE_SOURCE_CHANGED");
            if (request.TargetParentFolderId.HasValue && !await db.Folders.AsNoTracking().AnyAsync(f => f.Id == request.TargetParentFolderId
                && !f.IsDeleted && f.TenantId == drive.TenantId && f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId
                && f.AuthorizationVersion == destinationVersion, token))
                throw new BusinessRuleException("MOVE_DESTINATION_CHANGED");
            folder.ParentFolderId = request.TargetParentFolderId;
            folder.Name = newName;
            folder.AuthorizationVersion = checked(folder.AuthorizationVersion + 1);
            await BumpDescendantFilesAsync(db, folder.Id, folder.TenantId, Guid.NewGuid(), token);
        }, cancellationToken);

        return Result.Success(new FolderDto(
            folder.Id, folder.Name, folder.ParentFolderId,
            folder.DriveKind, folder.DriveOwnerId, folder.CreatedAt));
    }

    private static async Task<bool> IsDescendantAsync(
        IApplicationDbContext db, Guid ancestorId, Guid candidateId, CancellationToken ct)
    {
        var folders = await db.Folders.AsNoTracking()
            .Where(f => f.TenantId == db.Folders.Where(x => x.Id == ancestorId).Select(x => x.TenantId).FirstOrDefault())
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync(ct);

        var lookup = folders.ToDictionary(f => f.Id, f => f.ParentFolderId);
        var current = candidateId;
        var seen = new HashSet<Guid>();
        while (true)
        {
            if (!seen.Add(current)) return false;
            if (!lookup.TryGetValue(current, out var parentId) || parentId is null) return false;
            if (parentId.Value == ancestorId) return true;
            current = parentId.Value;
        }
    }

    private static async Task BumpDescendantFilesAsync(
        IApplicationDbContext db, Guid rootFolderId, Guid tenantId, Guid operationId, CancellationToken ct)
    {
        var allFolders = await db.Folders.AsNoTracking()
            .Where(f => f.TenantId == tenantId)
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync(ct);

        var affected = new HashSet<Guid> { rootFolderId };
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var f in allFolders)
                if (f.ParentFolderId.HasValue && affected.Contains(f.ParentFolderId.Value))
                    changed |= affected.Add(f.Id);
        }

        var files = await db.FileEntries
            .Where(f => f.TenantId == tenantId && !f.IsDeleted && f.FolderId.HasValue && affected.Contains(f.FolderId.Value))
            .ToListAsync(ct);

        foreach (var file in files)
        {
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = tenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentPermissionsChanged",
                IdempotencyKey = $"move-folder:{operationId:N}:{file.Id:N}",
                Payload = "{}"
            });
        }
    }
}
