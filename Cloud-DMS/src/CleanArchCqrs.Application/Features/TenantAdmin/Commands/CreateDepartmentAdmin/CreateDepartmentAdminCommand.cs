using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using MediatR;
using System.Collections.Generic;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;

public record DeptAdminExtraAllocation(Guid StorageProviderId, long QuotaBytes);

public record CreateDepartmentAdminCommand : IRequest<Result<UserDto>>
{
    public Guid TenantId { get; init; }
    public Guid? DepartmentId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string? PhoneNumber { get; init; }
    public long? StorageQuotaBytes { get; init; }
    public long? AdminPersonalQuotaBytes { get; init; }
    public Guid? StorageProviderId { get; init; }
    /// <summary>Các provider bổ sung ngoài provider chính. Xử lý trong command, không tách API riêng.</summary>
    public List<DeptAdminExtraAllocation> AdditionalAllocations { get; init; } = new();
}
