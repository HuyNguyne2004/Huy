using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.TrashFolder;

public sealed class TrashFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDriveTrashService trashService,
    ICurrentUserService currentUserService,
    IHandoverLockGuard lockGuard) : IRequestHandler<TrashFolderCommand, Result>
{
    public async Task<Result> Handle(TrashFolderCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var folder = await db.Folders.AsNoTracking()
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

            if (folder is null)
                return Result.Failure("Thư mục không tồn tại.");

            await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);
            await lockGuard.EnsureNotLockedForDeleteAsync(folder.Id, cancellationToken);

            var actorUserId = currentUserService.UserId
                ?? throw new BusinessRuleException("Không xác định được người dùng.");

            await trashService.TrashFolderAsync(request.FolderId, actorUserId, cancellationToken);
            return Result.Success();
        }
        catch (DriveAccessDeniedException)
        {
            throw; // Let middleware handle as 403
        }
        catch (BusinessRuleException ex)
        {
            return Result.Failure(ex.Message);
        }
        catch
        {
            return Result.Failure("Đã xảy ra lỗi, vui lòng thử lại.");
        }
    }
}
