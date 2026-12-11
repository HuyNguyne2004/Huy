using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Commands.UpdateQuotaRequest;

/// <summary>
/// Chỉnh sửa yêu cầu tăng quota đang ở trạng thái Pending của chính người dùng (US-02b).
/// Chỉ cho phép đổi RequestedAdditionalBytes và Reason; người duyệt và loại quota không đổi.
/// </summary>
public record UpdateQuotaRequestCommand(
    Guid RequestId,
    long RequestedAdditionalBytes,
    string Reason
) : IRequest<Result<QuotaRequestDto>>;

public class UpdateQuotaRequestCommandHandler : IRequestHandler<UpdateQuotaRequestCommand, Result<QuotaRequestDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;
    private readonly IQuotaNotificationService _notificationService;

    public UpdateQuotaRequestCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaFeatureGate quotaFeatureGate,
        IQuotaNotificationService notificationService)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaFeatureGate = quotaFeatureGate;
        _notificationService = notificationService;
    }

    public async Task<Result<QuotaRequestDto>> Handle(
        UpdateQuotaRequestCommand request,
        CancellationToken cancellationToken)
    {
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
            return Result<QuotaRequestDto>.Failure(QuotaRequestMessages.FeatureDisabled);

        if (!_currentUserService.UserId.HasValue)
            return Result<QuotaRequestDto>.Failure("Không xác định được người dùng.");

        if (request.RequestedAdditionalBytes <= 0)
            return Result<QuotaRequestDto>.Failure("Dung lượng yêu cầu phải lớn hơn 0.");

        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result<QuotaRequestDto>.Failure("Vui lòng nêu rõ lý do yêu cầu.");

        var currentUserId = _currentUserService.UserId.Value;

        var quotaRequest = await _context.QuotaRequests
            .Include(r => r.Approver)
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (quotaRequest == null)
            return Result<QuotaRequestDto>.Failure("Yêu cầu không tồn tại.");

        if (quotaRequest.RequesterId != currentUserId)
            return Result<QuotaRequestDto>.Failure("Bạn không có quyền chỉnh sửa yêu cầu này.");

        if (quotaRequest.Status != QuotaRequestStatus.Pending)
            return Result<QuotaRequestDto>.Failure("Chỉ có thể chỉnh sửa yêu cầu đang ở trạng thái Chờ duyệt.");

        quotaRequest.RequestedAdditionalBytes = request.RequestedAdditionalBytes;
        quotaRequest.Reason = request.Reason.Trim();

        var history = new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = currentUserId,
            QuotaRequestId = quotaRequest.Id,
            EventType = QuotaHistoryEventType.ManualAdjusted,
            OldQuotaBytes = quotaRequest.CurrentQuotaBytes,
            NewQuotaBytes = quotaRequest.CurrentQuotaBytes,
            Note = $"Người tạo chỉnh sửa yêu cầu: đổi thành {request.RequestedAdditionalBytes} byte.",
            OccurredAt = DateTime.UtcNow
        };

        await _context.QuotaHistories.AddAsync(history, cancellationToken);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<QuotaRequestDto>.Failure("Yêu cầu đã được xử lý đồng thời, không thể chỉnh sửa. Vui lòng tải lại trang.");
        }

        // Thông báo approver: người xin vừa sửa request
        // quotaRequest.Approver đã được load qua Include phía trên; chỉ cần load requester
        var requester = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == currentUserId, cancellationToken);

        if (quotaRequest.Approver != null && requester != null)
            await _notificationService.NotifyQuotaRequestUpdatedAsync(quotaRequest, quotaRequest.Approver, requester, cancellationToken);

        return Result<QuotaRequestDto>.Success(QuotaRequestDto.FromEntity(quotaRequest));
    }
}
