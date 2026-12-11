using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartments;

public class GetDepartmentsQueryHandler : IRequestHandler<GetDepartmentsQuery, Result<List<DepartmentDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthIdentityClient? _authIdentityClient;

    public GetDepartmentsQueryHandler(
        IApplicationDbContext context,
        IAuthIdentityClient? authIdentityClient = null)
    {
        _context = context;
        _authIdentityClient = authIdentityClient;
    }

    public async Task<Result<List<DepartmentDto>>> Handle(
        GetDepartmentsQuery request,
        CancellationToken cancellationToken)
    {
        var departments = await _context.Departments
            .AsNoTracking()
            .AsSplitQuery()
            .Where(d => d.TenantId == request.TenantId)
            .Include(d => d.Users)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync(cancellationToken);

        var deptIds = departments.Select(d => d.Id).ToList();

        // Compute StorageUsedBytes and provider breakdown from QuotaAllocations (OwnerKind == Department)
        var allocations = await _context.QuotaAllocations
            .AsNoTracking()
            .Include(qa => qa.StorageProvider)
            .Where(qa => qa.OwnerKind == QuotaOwnerKind.Department && deptIds.Contains(qa.OwnerId))
            .OrderBy(qa => qa.CreatedAt)
            .ToListAsync(cancellationToken);

        var allocationsByDept = allocations
            .GroupBy(qa => qa.OwnerId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var dtos = departments.Select(dept =>
        {
            var dto = DepartmentDto.FromEntity(dept);
            var deptRows = allocationsByDept.TryGetValue(dept.Id, out var rows)
                ? rows
                : new List<Domain.Entities.QuotaAllocation>();

            // Override StorageUsedBytes with allocation sum
            dto.StorageUsedBytes = deptRows.Sum(x => x.AllocatedToChildrenBytes);
            dto.Allocations = deptRows.Select(a => new CleanArchCqrs.Application.Features.SystemAdmin.DTOs.TenantQuotaAllocationDto
            {
                AllocationId = a.Id,
                StorageProviderId = a.StorageProviderId,
                StorageProviderName = a.StorageProvider?.Name,
                StorageProviderType = a.StorageProvider?.Type,
                GrantedBytes = a.GrantedBytes,
                AllocatedToChildrenBytes = a.AllocatedToChildrenBytes,
                UsedBytes = a.UsedBytes,
                CreatedAt = a.CreatedAt
            }).ToList();

            // IsVacant: no active user with DepartmentAdmin role in this dept
            dto.IsVacant = !dept.Users.Any(u =>
                u.IsActive &&
                u.DepartmentId == dept.Id &&
                u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"));
            return dto;
        }).ToList();

        if (_authIdentityClient != null)
        {
            var pendingLeads = dtos
                .Where(d => d.IsLeadPendingActivation && d.AdminIsActive && d.AdminId.HasValue)
                .ToList();

            if (pendingLeads.Count > 0)
            {
                await Task.WhenAll(pendingLeads.Select(async dto =>
                {
                    try
                    {
                        var activated = await _authIdentityClient.IsActivatedAsync(dto.AdminId!.Value, cancellationToken);
                        if (activated)
                        {
                            dto.IsLeadPendingActivation = false;
                        }
                    }
                    catch (SecurityUnavailableException)
                    {
                        // Keep pending status if Auth service is unavailable
                    }
                }));
            }
        }

        return Result<List<DepartmentDto>>.Success(dtos);
    }
}
