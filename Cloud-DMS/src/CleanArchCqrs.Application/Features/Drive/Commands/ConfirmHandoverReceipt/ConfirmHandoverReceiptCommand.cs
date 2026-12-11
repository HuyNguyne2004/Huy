using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;

public sealed record ConfirmHandoverReceiptCommand(Guid FolderId) : IRequest<Result<ConfirmHandoverReceiptResultDto>>;

public sealed record ConfirmHandoverReceiptResultDto(Guid FolderId, string FolderName);

public sealed class ConfirmHandoverReceiptCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    ICurrentUserService currentUserService)
    : IRequestHandler<ConfirmHandoverReceiptCommand, Result<ConfirmHandoverReceiptResultDto>>
{
    public async Task<Result<ConfirmHandoverReceiptResultDto>> Handle(
        ConfirmHandoverReceiptCommand request,
        CancellationToken cancellationToken)
    {
        var folder = await db.Folders
            .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

        if (folder is null || folder.IsDeleted)
            return Result.Failure<ConfirmHandoverReceiptResultDto>("Thư mục không tồn tại.");

        // @ears EARS-26 (v2.0.0): Thư mục bàn giao tại Kho chung (DepartmentShared) không có bước
        // xác nhận tiếp nhận. Từ chối NGAY trước mọi kiểm tra quyền, truy vấn, gọi provider hoặc thay
        // đổi dữ liệu để đảm bảo thao tác không có side effect.
        if (folder.DriveKind == DriveKind.DepartmentShared)
            return Result.Failure<ConfirmHandoverReceiptResultDto>(HandoverMessages.SharedNoConfirm);

        var currentUserId = currentUserService.UserId;

        // Chỉ hỗ trợ Personal drive (luồng bàn giao Trưởng phòng): người xác nhận phải là chủ drive.
        if (folder.DriveKind != DriveKind.Personal || folder.DriveOwnerId != currentUserId)
            return Result.Failure<ConfirmHandoverReceiptResultDto>(HandoverMessages.NotOwner);

        if (!folder.IsPendingHandover)
            return Result.Failure<ConfirmHandoverReceiptResultDto>(HandoverMessages.NotPending);

        await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);

        // Giải phóng read-only lock: tắt cờ bàn giao, tăng AuthorizationVersion để vô hiệu token cache.
        folder.IsPendingHandover = false;
        folder.AuthorizationVersion = checked(folder.AuthorizationVersion + 1);

        db.AuditLogs.Add(new AuditLog
        {
            TenantId = folder.TenantId,
            UserId = currentUserId,
            Action = "CONFIRM_HANDOVER_RECEIPT",
            EntityName = nameof(Folder),
            EntityId = folder.Id,
            Details = $"Xác nhận tiếp nhận thư mục bàn giao '{folder.Name}'."
        });

        await db.SaveChangesAsync(cancellationToken);

        return Result.Success(new ConfirmHandoverReceiptResultDto(folder.Id, folder.Name));
    }
}
