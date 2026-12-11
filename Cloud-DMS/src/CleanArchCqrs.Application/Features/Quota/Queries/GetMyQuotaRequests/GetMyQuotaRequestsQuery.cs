using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetMyQuotaRequests;

/// <summary>
/// Lấy toàn bộ lịch sử yêu cầu quota của chính người dùng hiện tại (mọi status), mới nhất trước.
/// </summary>
public sealed record GetMyQuotaRequestsQuery(
    string? Status,
    int Page = 1,
    int PageSize = 10
) : IRequest<Result<PagedResult<QuotaRequestDto>>>;

public sealed class GetMyQuotaRequestsQueryHandler
    : IRequestHandler<GetMyQuotaRequestsQuery, Result<PagedResult<QuotaRequestDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;

    public GetMyQuotaRequestsQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaFeatureGate quotaFeatureGate)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaFeatureGate = quotaFeatureGate;
    }

    public async Task<Result<PagedResult<QuotaRequestDto>>> Handle(
        GetMyQuotaRequestsQuery request,
        CancellationToken cancellationToken)
    {
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
            return Result<PagedResult<QuotaRequestDto>>.Failure(QuotaRequestMessages.FeatureDisabled);

        if (!_currentUserService.UserId.HasValue)
            return Result<PagedResult<QuotaRequestDto>>.Failure("Không xác định được người dùng.");

        var userId = _currentUserService.UserId.Value;
        var page = request.Page < 1 ? 1 : request.Page;
        var pageSize = Math.Clamp(request.PageSize, 1, 50);

        var query = _context.QuotaRequests
            .AsNoTracking()
            .Include(r => r.Approver)
            .Where(r => r.RequesterId == userId);

        // Lọc theo status nếu có
        if (!string.IsNullOrWhiteSpace(request.Status)
            && Enum.TryParse<QuotaRequestStatus>(request.Status, ignoreCase: true, out var parsedStatus))
        {
            query = query.Where(r => r.Status == parsedStatus);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(r => r.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var pagedResult = new PagedResult<QuotaRequestDto>
        {
            Items = items.Select(QuotaRequestDto.FromEntity).ToList(),
            TotalCount = totalCount,
            PageNumber = page,
            PageSize = pageSize,
        };

        return Result<PagedResult<QuotaRequestDto>>.Success(pagedResult);
    }
}
