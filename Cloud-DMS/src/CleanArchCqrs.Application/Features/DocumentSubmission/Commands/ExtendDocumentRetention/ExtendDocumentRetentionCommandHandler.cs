using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Retention;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;

/// <summary>
/// Handler gia hạn thời hạn lưu trữ tệp tin: Cập nhật ExpiresAt và reset ExpiryWarningSentAt.
/// </summary>
public class ExtendDocumentRetentionCommandHandler : IRequestHandler<ExtendDocumentRetentionCommand, Result<DateTimeOffset>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<ExtendDocumentRetentionCommandHandler> _logger;

    public ExtendDocumentRetentionCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<ExtendDocumentRetentionCommandHandler> logger)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
    }

    public async Task<Result<DateTimeOffset>> Handle(ExtendDocumentRetentionCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        var currentTenantId = _currentUserService.TenantId;
        if (!currentUserId.HasValue || !currentTenantId.HasValue)
        {
            return Result<DateTimeOffset>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng hoặc tổ chức.");
        }

        // Anti-BOLA/IDOR: Cô lập tệp theo Tenant của người gọi, không tin FileId xuyên tổ chức.
        var fileEntry = await _context.FileEntries
            .FirstOrDefaultAsync(
                f => f.Id == request.FileId
                     && f.TenantId == currentTenantId.Value
                     && !f.IsDeleted,
                cancellationToken);

        if (fileEntry == null)
        {
            return Result<DateTimeOffset>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");
        }

        // Chỉ gia hạn được tệp đang hoạt động; tệp đã vào thùng rác phải khôi phục trước.
        if (fileEntry.Lifecycle != Domain.Enums.FileLifecycle.Active)
        {
            return Result<DateTimeOffset>.Failure("Chỉ có thể gia hạn tệp tin đang hoạt động. Vui lòng khôi phục tệp từ thùng rác trước khi gia hạn.");
        }

        // Kiểm tra quyền sở hữu (Anti-IDOR): chủ sở hữu tệp, TenantAdmin cùng tổ chức, hoặc DepartmentAdmin với Kho chung phòng.
        if (!await FileRetentionAuthorization.CanManageRetentionAsync(_context, _currentUserService, fileEntry, cancellationToken))
        {
            return Result<DateTimeOffset>.Failure("Bạn không có quyền gia hạn thời gian lưu trữ của tệp tin này.");
        }

        // Tính toán mốc thời gian hết hạn mới
        var baseDate = fileEntry.ExpiresAt.HasValue && fileEntry.ExpiresAt.Value > DateTimeOffset.UtcNow
            ? fileEntry.ExpiresAt.Value
            : DateTimeOffset.UtcNow;

        fileEntry.ExpiresAt = baseDate.AddDays(request.AdditionalDays);
        // Reset chu kỳ cảnh báo để nhắc lại từ mốc 7 ngày ở vòng đời mới.
        fileEntry.ExpiryReminderStage = null;
        fileEntry.ExpiryWarningSentAt = null;
        fileEntry.SetUpdatedAt();

        // Ghi AuditLog
        _context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = fileEntry.TenantId,
            UserId = currentUserId.Value,
            Action = "ExtendFileRetention",
            EntityName = "FileEntry",
            Details = $"Gia hạn lưu trữ thêm {request.AdditionalDays} ngày cho tệp '{fileEntry.Name}'. Mốc hết hạn mới: {fileEntry.ExpiresAt:dd/MM/yyyy HH:mm:ss} UTC.",
            CreatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Gia hạn tệp {FileId} thành công thêm {Days} ngày. ExpiresAt mới: {ExpiresAt}",
            fileEntry.Id, request.AdditionalDays, fileEntry.ExpiresAt);

        return Result<DateTimeOffset>.Success(fileEntry.ExpiresAt.Value);
    }
}
