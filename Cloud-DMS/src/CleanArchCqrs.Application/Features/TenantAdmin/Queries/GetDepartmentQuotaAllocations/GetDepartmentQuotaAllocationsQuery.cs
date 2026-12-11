using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentQuotaAllocations;

public record GetDepartmentQuotaAllocationsQuery(Guid TenantId, Guid DepartmentId)
    : IRequest<Result<DepartmentQuotaAllocationsDto>>;

public sealed class GetDepartmentQuotaAllocationsQueryHandler
    : IRequestHandler<GetDepartmentQuotaAllocationsQuery, Result<DepartmentQuotaAllocationsDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService   _currentUserService;
    private readonly IQuotaAllocationService _quotaAllocations;

    public GetDepartmentQuotaAllocationsQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService   currentUserService, IQuotaAllocationService quotaAllocations)
    {
        _context            = context;
        _currentUserService = currentUserService;
        _quotaAllocations = quotaAllocations;
    }

    public async Task<Result<DepartmentQuotaAllocationsDto>> Handle(
        GetDepartmentQuotaAllocationsQuery request,
        CancellationToken cancellationToken)
    {
        // ── Kiểm tra quyền: chỉ TenantAdmin (không có nhánh SystemAdmin — SPEC §2, EARS-DQP-20) ──
        if (_currentUserService.Role != "TenantAdmin")
            return Result<DepartmentQuotaAllocationsDto>.Failure(
                "Bạn không có quyền xem hạn mức phòng ban của tổ chức này.");

        var callerTenantId = _currentUserService.TenantId;
        if (!callerTenantId.HasValue && _currentUserService.UserId.HasValue)
        {
            callerTenantId = await _context.Users
                .Where(u => u.Id == _currentUserService.UserId.Value)
                .Select(u => u.TenantId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (!callerTenantId.HasValue || callerTenantId.Value != request.TenantId)
            return Result<DepartmentQuotaAllocationsDto>.Failure(
                "Bạn không có quyền xem hạn mức phòng ban của tổ chức này.");

        // ── Load phòng ban (EARS-DQP-21) ──
        var department = await _context.Departments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                d => d.Id == request.DepartmentId && d.TenantId == request.TenantId,
                cancellationToken);

        if (department is null)
            return Result<DepartmentQuotaAllocationsDto>.Failure(
                "Không tìm thấy Phòng ban tương ứng trong tổ chức.");

        // ── Query 1: dòng QuotaAllocation của phòng ban ──
        var deptRows = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == request.DepartmentId)
            .ToListAsync(cancellationToken);

        // ── Query 2: dòng QuotaAllocation của Tenant trên mọi provider ──
        var tenantRows = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == request.TenantId)
            .ToListAsync(cancellationToken);

        // Tập provider cần trả: {phòng ban đang có} ∪ {tenant còn trống}
        var deptProviderIds   = deptRows.Select(r => r.StorageProviderId).ToHashSet();
        var tenantFreeByProv  = tenantRows
            .GroupBy(r => r.StorageProviderId)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(r => Math.Max(0L, r.GrantedBytes - r.AllocatedToChildrenBytes)));

        var allProviderIds = deptProviderIds
            .Union(tenantFreeByProv.Where(kv => kv.Value > 0).Select(kv => kv.Key))
            .ToList();

        // ── Query 3: tên + type của provider ──
        var providers = await _context.StorageProviders
            .AsNoTracking()
            .Where(p => allProviderIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, Type = p.Type.ToString() })
            .ToListAsync(cancellationToken);

        var providerMap = providers.ToDictionary(p => p.Id);

        // ── Dựng danh sách dòng Tenant theo thứ tự FIFO (RootCreatedAt, CreatedAt) ──
        // Lấy RootCreatedAt: với dòng Tenant, Root == bản thân (Id == RootAllocationId).
        var tenantFifoOrder = tenantRows
            .GroupBy(r => r.StorageProviderId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(r => r.CreatedAt).First().CreatedAt);

        var protectedReducible = await _quotaAllocations.GetReducibleByProviderAsync(QuotaOwnerKind.Department, department.Id, cancellationToken);
        var totalReducible = await _quotaAllocations.GetReducibleBytesAsync(QuotaOwnerKind.Department, department.Id, cancellationToken);
        var userBudgets = await _context.UserStorageQuotas.IgnoreQueryFilters()
            .Where(q => q.DepartmentId == department.Id || q.DepartmentId == null && q.User.DepartmentId == department.Id)
            .SumAsync(q => q.QuotaBytes, cancellationToken);
        // ── Xây dựng items ──
        var items = allProviderIds
            .Select(pid =>
            {
                var rows        = deptRows.Where(r => r.StorageProviderId == pid).ToList();
                long granted    = rows.Sum(r => r.GrantedBytes);
                long children   = rows.Sum(r => r.AllocatedToChildrenBytes);
                long used       = rows.Sum(r => r.UsedBytes);
                long reducible  = protectedReducible.GetValueOrDefault(pid);
                long tenantFree = tenantFreeByProv.GetValueOrDefault(pid, 0L);

                var prov = providerMap.TryGetValue(pid, out var p) ? p : null;
                return new DepartmentQuotaAllocationItemDto
                {
                    StorageProviderId          = pid,
                    StorageProviderName        = prov?.Name ?? pid.ToString(),
                    ProviderType               = prov?.Type ?? string.Empty,
                    GrantedBytes               = granted,
                    AllocatedToChildrenBytes   = children,
                    UsedBytes                  = used,
                    ReducibleBytes             = reducible,
                    TenantFreeBytes            = tenantFree,
                };
            })
            // Sort theo FIFO của dòng Tenant: provider nào cấp trước thì hiện trước
            .OrderBy(item => tenantFifoOrder.TryGetValue(item.StorageProviderId, out var t) ? t : DateTime.MaxValue)
            .ToList();

        var dto = new DepartmentQuotaAllocationsDto
        {
            DepartmentId      = department.Id,
            DepartmentName    = department.Name,
            TotalGrantedBytes = deptRows.Sum(r => r.GrantedBytes),
            MinimumTotalQuotaBytes = Math.Max(Math.Max(department.UsedBytes, checked(userBudgets + department.SharedQuotaBytes)),
                deptRows.Sum(r => r.GrantedBytes) - totalReducible),
            Items             = items,
        };

        return Result<DepartmentQuotaAllocationsDto>.Success(dto);
    }
}
