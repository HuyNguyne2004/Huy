using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetMyPendingQuotaRequest;

/// <summary>
/// Lấy yêu cầu xin tăng quota đang ở trạng thái Pending của chính người dùng hiện tại (nếu có).
/// </summary>
public sealed record GetMyPendingQuotaRequestQuery(string QuotaType = "Storage")
    : IRequest<Result<QuotaRequestDto?>>;

public sealed class GetMyPendingQuotaRequestQueryHandler
    : IRequestHandler<GetMyPendingQuotaRequestQuery, Result<QuotaRequestDto?>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;

    public GetMyPendingQuotaRequestQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaFeatureGate quotaFeatureGate)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaFeatureGate = quotaFeatureGate;
    }

    public async Task<Result<QuotaRequestDto?>> Handle(
        GetMyPendingQuotaRequestQuery request,
        CancellationToken cancellationToken)
    {
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result<QuotaRequestDto?>.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return Result<QuotaRequestDto?>.Failure("Không xác định được người dùng.");
        }

        var userId = _currentUserService.UserId.Value;
        var quotaType = string.IsNullOrWhiteSpace(request.QuotaType) ? "Storage" : request.QuotaType.Trim();

        var pending = await _context.QuotaRequests
            .AsNoTracking()
            .Include(r => r.Approver)
            .Where(r => r.RequesterId == userId
                && r.QuotaType == quotaType
                && r.Status == QuotaRequestStatus.Pending)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return Result<QuotaRequestDto?>.Success(
            pending == null ? null : QuotaRequestDto.FromEntity(pending));
    }
}
