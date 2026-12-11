using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.MoveFile;

public sealed class MoveFileCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IHandoverLockGuard lockGuard, IPhysicalFirstMoveService physicalMove) : IRequestHandler<MoveFileCommand, Result<DriveFileDto>>
{
    public async Task<Result<DriveFileDto>> Handle(MoveFileCommand request, CancellationToken cancellationToken)
    {
        var file = await db.FileEntries.FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken);
        if (file is null || file.IsDeleted || file.Lifecycle != FileLifecycle.Active)
            return Result.Failure<DriveFileDto>("Tệp không tồn tại.");

        var drive = await driveAccessService.EnsureCanManageAsync(file.DriveKind, file.DriveOwnerId, cancellationToken);

        // Guard source folder
        try { await lockGuard.EnsureNotLockedAsync(file.FolderId, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<DriveFileDto>(ex.Message); }

        long? destinationVersion = null;
        if (request.TargetFolderId.HasValue)
        {
            var target = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.TargetFolderId.Value, cancellationToken);

            if (target is null || target.IsDeleted)
                return Result.Failure<DriveFileDto>("Thư mục đích không tồn tại hoặc đã bị xoá.");

            if (target.TenantId != file.TenantId || target.DriveKind != file.DriveKind || target.DriveOwnerId != file.DriveOwnerId)
                return Result.Failure<DriveFileDto>("Không thể di chuyển tệp sang Drive khác.");
            destinationVersion = target.AuthorizationVersion;

            // Guard destination folder
            try { await lockGuard.EnsureNotLockedAsync(request.TargetFolderId, cancellationToken); }
            catch (BusinessRuleException ex) { return Result.Failure<DriveFileDto>(ex.Message); }
        }

        if (file.TenantId != drive.TenantId) return Result.Failure<DriveFileDto>("MOVE_TENANT_MISMATCH");
        var sourceVersion = file.AuthorizationVersion;
        // Handle name clash at destination - auto-rename
        var siblingsQuery = db.FileEntries.AsNoTracking()
            .Where(f => f.Id != file.Id
                        && !f.IsDeleted
                        && f.DriveKind == file.DriveKind
                        && f.DriveOwnerId == file.DriveOwnerId
                        && f.TenantId == file.TenantId
                        && f.FolderId == request.TargetFolderId);

        var siblingNames = await siblingsQuery.Select(f => f.Name).ToListAsync(cancellationToken);
        var newName = FileNameRules.AutoRenameCandidate(file.Name, siblingNames);

        await physicalMove.ExecuteAsync(new(false, file.Id, request.TargetFolderId, drive, sourceVersion, newName, request.RequestKey), async token =>
        {
            await driveAccessService.EnsureCanManageAsync(file.DriveKind, file.DriveOwnerId, token);
            await lockGuard.EnsureNotLockedAsync(file.FolderId, token);
            await lockGuard.EnsureNotLockedAsync(request.TargetFolderId, token);
            var current = await db.FileEntries.AsNoTracking().SingleAsync(f => f.Id == file.Id, token);
            if (current.IsDeleted || current.Lifecycle != FileLifecycle.Active || current.TenantId != drive.TenantId
                || current.DriveKind != drive.Kind || current.DriveOwnerId != drive.OwnerId
                || current.AuthorizationVersion != sourceVersion || current.FolderId != file.FolderId)
                throw new BusinessRuleException("MOVE_SOURCE_CHANGED");
            if (request.TargetFolderId.HasValue && !await db.Folders.AsNoTracking().AnyAsync(f => f.Id == request.TargetFolderId
                && !f.IsDeleted && f.TenantId == drive.TenantId && f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId
                && f.AuthorizationVersion == destinationVersion, token))
                throw new BusinessRuleException("MOVE_DESTINATION_CHANGED");
            file.FolderId = request.TargetFolderId;
            file.Name = newName;
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);

            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = file.TenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentPermissionsChanged",
                IdempotencyKey = $"move-file:{file.Id:N}:{Guid.NewGuid():N}",
                Payload = "{}"
            });

        }, cancellationToken);

        return Result.Success(new DriveFileDto(
            file.Id, file.Name, file.SizeBytes, file.FolderId,
            file.DriveKind, file.DriveOwnerId, file.CreatedAt, file.ArchiveKind, file.OriginalSizeBytes));
    }
}
