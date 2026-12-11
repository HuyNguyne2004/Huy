using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;

public sealed class RenameFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IHandoverLockGuard lockGuard, IFolderStorageLifecycle storageLifecycle,
    IPhysicalFirstMoveService physicalMove) : IRequestHandler<RenameFolderCommand, Result<FolderDto>>
{
    public async Task<Result<FolderDto>> Handle(RenameFolderCommand request, CancellationToken cancellationToken)
    {
        var nameError = FolderNameRules.Validate(request.Name);
        if (nameError != null)
            return Result.Failure<FolderDto>(nameError);

        var trimmedName = request.Name.Trim();

        var folder = await db.Folders.FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);
        if (folder is null || folder.IsDeleted)
            return Result.Failure<FolderDto>("Thư mục không tồn tại.");

        // Verify caller can manage this drive
        var drive = await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);

        try { await lockGuard.EnsureNotLockedAsync(folder.Id, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<FolderDto>(ex.Message); }

        // Check sibling duplicate
        var siblingsQuery = db.Folders.AsNoTracking()
            .Where(f => f.Id != folder.Id
                        && !f.IsDeleted
                        && f.DriveKind == folder.DriveKind
                        && f.DriveOwnerId == folder.DriveOwnerId
                        && f.TenantId == folder.TenantId);

        if (folder.ParentFolderId.HasValue)
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == folder.ParentFolderId);
        else
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == null);

        var siblingNames = await siblingsQuery.Select(f => f.Name).ToListAsync(cancellationToken);
        if (siblingNames.Any(n => string.Equals(n, trimmedName, StringComparison.OrdinalIgnoreCase)))
            return Result.Failure<FolderDto>("Đã có thư mục cùng tên trong thư mục này.");

        await storageLifecycle.EnsureAsync(folder.Id, cancellationToken);
        var version = folder.AuthorizationVersion;
        await physicalMove.ExecuteAsync(new(true, folder.Id, folder.ParentFolderId, drive, version, trimmedName), async ct =>
        {
            await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, ct);
            await lockGuard.EnsureNotLockedAsync(folder.Id, ct);
            folder.Name = trimmedName;
            folder.AuthorizationVersion++;
        }, cancellationToken);

        return Result.Success(new FolderDto(
            folder.Id, folder.Name, folder.ParentFolderId,
            folder.DriveKind, folder.DriveOwnerId, folder.CreatedAt));
    }
}
