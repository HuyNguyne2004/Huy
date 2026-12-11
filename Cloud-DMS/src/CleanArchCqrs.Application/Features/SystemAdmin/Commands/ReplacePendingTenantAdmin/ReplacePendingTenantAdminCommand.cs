using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReplacePendingTenantAdmin;

/// <summary>
/// Command thay thế Quản trị viên Doanh nghiệp đang chờ kích hoạt (hủy lời mời cũ và mời Gmail mới).
/// </summary>
public sealed record ReplacePendingTenantAdminCommand(
    Guid TenantId,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber = null,
    string? Note = null
) : IRequest<Result<ReplacePendingTenantAdminResultDto>>;
