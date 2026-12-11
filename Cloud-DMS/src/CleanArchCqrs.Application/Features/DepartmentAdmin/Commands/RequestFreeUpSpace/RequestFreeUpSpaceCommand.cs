using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.RequestFreeUpSpace;

public record RequestFreeUpSpaceCommand(Guid DepartmentId, Guid UserId) : IRequest<Result>;

public class RequestFreeUpSpaceCommandHandler : IRequestHandler<RequestFreeUpSpaceCommand, Result>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ISystemNotifier _notifier;

    public RequestFreeUpSpaceCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ISystemNotifier notifier)
    {
        _context = context;
        _currentUserService = currentUserService;
        _notifier = notifier;
    }

    public async Task<Result> Handle(RequestFreeUpSpaceCommand request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.UserId.HasValue)
            return Result.Failure("Yêu cầu chưa được xác thực.");

        var department = await _context.Departments
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, cancellationToken);

        if (department == null)
            return Result.Failure("Không tìm thấy thông tin Phòng ban.");

        var callerRole = _currentUserService.Role;
        if (callerRole == "DepartmentAdmin")
        {
            if (_currentUserService.DepartmentId != request.DepartmentId)
                return Result.Failure("Bạn không có quyền quản lý hạn mức của phòng ban khác.");
        }
        else if (callerRole == "TenantAdmin")
        {
            if (department.TenantId != _currentUserService.TenantId)
                return Result.Failure("Bạn không có quyền quản lý hạn mức của phòng ban này.");
        }
        else if (callerRole != "SystemAdmin")
        {
            return Result.Failure("Bạn không có quyền phân bổ hạn mức người dùng.");
        }

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user == null)
            return Result.Failure("Không tìm thấy thông tin người dùng.");

        if (!user.DepartmentId.HasValue || user.DepartmentId.Value != department.Id)
            return Result.Failure("Người dùng không thuộc phòng ban được chỉ định.");

        var caller = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == _currentUserService.UserId!.Value, cancellationToken);
        var callerName = caller?.FullName ?? "Quản trị viên";

        var userQuota = await _context.UserStorageQuotas
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.UserId == user.Id, cancellationToken);

        // Lấy các QuotaAllocation thuộc user để join với FileEntries
        var userAllocationIds = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == user.Id)
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);

        var top10Files = await _context.FileEntries
            .AsNoTracking()
            .Where(f => f.QuotaAllocationId.HasValue
                     && userAllocationIds.Contains(f.QuotaAllocationId.Value)
                     && f.QuotaReleasedAt == null)
            .OrderByDescending(f => f.SizeBytes)
            .Take(10)
            .Select(f => new { f.Name, f.SizeBytes, f.IsDeleted })
            .ToListAsync(cancellationToken);

        var quotaLine = userQuota != null
            ? $"Dung lượng đang dùng: {FormatBytes(userQuota.UsedBytes)} / {FormatBytes(userQuota.QuotaBytes)}"
            : "Dung lượng: không có thông tin";

        var fileList = string.Join("\n", top10Files.Select(f =>
            $"• {f.Name} ({FormatBytes(f.SizeBytes)}){(f.IsDeleted ? " (trong thùng rác)" : "")}"));

        var content = $"{callerName} yêu cầu bạn giải phóng dung lượng lưu trữ.\n" +
                      $"{quotaLine}\n\n" +
                      $"10 tệp lớn nhất của bạn:\n{fileList}\n\n" +
                      $"Tệp trong thùng rác vẫn được tính, hãy dọn thùng rác sau khi xoá.";

        await _notifier.NotifyAsync(
            new[] { user },
            "Yêu cầu giải phóng dung lượng",
            content,
            NotificationType.General,
            cancellationToken);

        return Result.Success();
    }
}
