using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentDetail;

public class GetDepartmentDetailQueryHandler : IRequestHandler<GetDepartmentDetailQuery, Result<DepartmentDetailDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthIdentityClient? _authIdentityClient;

    public GetDepartmentDetailQueryHandler(
        IApplicationDbContext context,
        IAuthIdentityClient? authIdentityClient = null)
    {
        _context = context;
        _authIdentityClient = authIdentityClient;
    }

    public async Task<Result<DepartmentDetailDto>> Handle(
        GetDepartmentDetailQuery query,
        CancellationToken cancellationToken)
    {
        var department = await _context.Departments
            .AsNoTracking()
            .AsSplitQuery()
            .Include(d => d.Users)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(d => d.Id == query.DepartmentId, cancellationToken);

        if (department == null || department.TenantId != query.TenantId)
            return Result<DepartmentDetailDto>.Failure("Not found");

        // UsedBytes from QuotaAllocations
        var usedBytes = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(qa => qa.OwnerKind == QuotaOwnerKind.Department && qa.OwnerId == department.Id)
            .SumAsync(qa => qa.AllocatedToChildrenBytes, cancellationToken);

        // Lead: User with DepartmentAdmin role in this dept (active or invited/inactive)
        var leadUser = department.Users
            .Where(u => u.DepartmentId == department.Id &&
                        u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"))
            .OrderByDescending(u => u.IsActive)
            .FirstOrDefault();

        // IsVacant: no active DepartmentAdmin
        bool isVacant = !department.Users.Any(u =>
            u.IsActive &&
            u.DepartmentId == department.Id &&
            u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"));

        bool isLeadPendingActivation = false;
        if (leadUser != null)
        {
            if (!leadUser.IsActive)
            {
                isLeadPendingActivation = true;
            }
            else if (!leadUser.EmailConfirmed)
            {
                if (_authIdentityClient != null)
                {
                    try
                    {
                        var activated = await _authIdentityClient.IsActivatedAsync(leadUser.Id, cancellationToken);
                        isLeadPendingActivation = !activated;
                    }
                    catch (SecurityUnavailableException)
                    {
                        isLeadPendingActivation = true;
                    }
                }
                else
                {
                    isLeadPendingActivation = true;
                }
            }
        }

        // Employees: active users with Employee role, optionally filtered by SearchTerm
        var search = query.SearchTerm?.Trim().ToLower();
        var employees = department.Users
            .Where(u => u.IsActive &&
                        u.DepartmentId == department.Id &&
                        u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "Employee") &&
                        (string.IsNullOrEmpty(search) ||
                         u.FullName.ToLower().Contains(search) ||
                         u.Email.ToLower().Contains(search) ||
                         (u.PhoneNumber != null && u.PhoneNumber.Contains(search))))
            .Select(u => new DepartmentMemberDto(u.Id, u.FullName, u.Email, u.PhoneNumber, u.IsActive, u.EmailConfirmed))
            .ToList();

        var leadDto = leadUser != null
            ? new DepartmentMemberDto(leadUser.Id, leadUser.FullName, leadUser.Email, leadUser.PhoneNumber, leadUser.IsActive, leadUser.EmailConfirmed)
            : null;

        var dto = new DepartmentDetailDto(
            Id: department.Id,
            Name: department.Name,
            Code: department.Code,
            Description: department.Description,
            QuotaBytes: department.QuotaBytes,
            UsedBytes: usedBytes,
            IsVacant: isVacant,
            Lead: leadDto,
            Employees: employees,
            IsLeadPendingActivation: isLeadPendingActivation,
            IsActive: department.IsActive);

        return Result<DepartmentDetailDto>.Success(dto);
    }
}
