using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Retention;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateFileRetention;

/// <summary>
/// Handler cập nhật trực tiếp thời hạn lưu trữ tệp tin: cho phép Owner, TenantAdmin, hoặc DepartmentAdmin (với Kho chung phòng).
/// @ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-05
/// </summary>
public class UpdateFileRetentionCommandHandler : IRequestHandler<UpdateFileRetentionCommand, Result<DateTimeOffset>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<UpdateFileRetentionCommandHandler> _logger;
    private readonly IConfiguration? _configuration;

    public UpdateFileRetentionCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<UpdateFileRetentionCommandHandler> logger,
        IConfiguration? configuration = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task<Result<DateTimeOffset>> Handle(UpdateFileRetentionCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        var currentTenantId = _currentUserService.TenantId;
        if (!currentUserId.HasValue || !currentTenantId.HasValue)
        {
            return Result<DateTimeOffset>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng hoặc tổ chức.");
        }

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

        if (fileEntry.Lifecycle != FileLifecycle.Active)
        {
            return Result<DateTimeOffset>.Failure("Chỉ có thể cập nhật thời hạn tệp tin đang hoạt động. Vui lòng khôi phục tệp từ thùng rác trước.");
        }

        if (!await FileRetentionAuthorization.CanManageRetentionAsync(_context, _currentUserService, fileEntry, cancellationToken))
        {
            return Result<DateTimeOffset>.Failure("Bạn không có quyền thay đổi thời gian lưu trữ của tệp tin này.");
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var maxDays = FileRetentionPolicy.ResolveMaxDays(_configuration);
        DateTimeOffset nextExpiresAt;
        if (request.RetentionDays.HasValue)
        {
            if (!FileRetentionPolicy.IsValidRetentionDays(request.RetentionDays.Value, _configuration))
            {
                return Result<DateTimeOffset>.Failure(FileRetentionPolicy.GetInvalidRetentionDaysMessage(maxDays));
            }
            nextExpiresAt = FileRetentionPolicy.ComputeExpiresAt(request.RetentionDays.Value, nowUtc);
        }
        else if (request.NewExpiresAt.HasValue)
        {
            var target = request.NewExpiresAt.Value.ToUniversalTime();
            if (target <= nowUtc || target > nowUtc.AddDays(maxDays + 1))
            {
                return Result<DateTimeOffset>.Failure($"Ngày hết hạn mới phải nằm trong tương lai và không vượt quá {maxDays} ngày.");
            }
            nextExpiresAt = target;
        }
        else
        {
            return Result<DateTimeOffset>.Failure("Vui lòng cung cấp số ngày lưu trữ mới hoặc ngày hết hạn mới.");
        }

        var oldExpiresAt = fileEntry.ExpiresAt;
        fileEntry.ExpiresAt = nextExpiresAt;
        fileEntry.ExpiryReminderStage = null;
        fileEntry.ExpiryWarningSentAt = null;
        fileEntry.SetUpdatedAt();

        _context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = fileEntry.TenantId,
            DepartmentId = fileEntry.DepartmentId,
            UserId = currentUserId.Value,
            Action = "UpdateFileRetention",
            EntityName = "FileEntry",
            EntityId = fileEntry.Id,
            Details = $"Cập nhật thời hạn lưu trữ cho tệp '{fileEntry.Name}' từ {(oldExpiresAt.HasValue ? oldExpiresAt.Value.ToString("dd/MM/yyyy HH:mm:ss") + " UTC" : "không giới hạn")} thành {nextExpiresAt:dd/MM/yyyy HH:mm:ss} UTC.",
            CreatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Cập nhật thời hạn tệp {FileId} thành công. ExpiresAt mới: {ExpiresAt}",
            fileEntry.Id, fileEntry.ExpiresAt);

        return Result<DateTimeOffset>.Success(fileEntry.ExpiresAt.Value);
    }
}
