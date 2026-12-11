using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.ReplacePendingDepartmentLead;

/// <summary>
/// Command thay thế Trưởng phòng ban đang chờ kích hoạt (chuyển giao tài sản số và quota sang người mới).
/// </summary>
public sealed record ReplacePendingDepartmentLeadCommand(
    Guid TenantId,
    Guid DepartmentId,
    Guid? TargetUserId = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    string? Note = null
) : IRequest<Result<ReplacePendingDepartmentLeadResultDto>>;
