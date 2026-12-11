using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Invitations.Commands.ResendInvitation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation;

/// <summary>
/// Legacy adapter: delegates to the unified <see cref="ResendInvitationCommand"/> which has
/// rate-limiting (EARS-09), coordinator sync (REQ-RS-001/002) and proper Auth provisioning.
/// </summary>
public sealed class ResendVacantTenantAdminInvitationCommandHandler : IRequestHandler<ResendVacantTenantAdminInvitationCommand, Result<ResendVacantTenantAdminInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ISender _mediator;

    public ResendVacantTenantAdminInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ISender mediator)
    {
        _context = context;
        _currentUserService = currentUserService;
        _mediator = mediator;
    }

    public async Task<Result<ResendVacantTenantAdminInvitationResultDto>> Handle(
        ResendVacantTenantAdminInvitationCommand request, CancellationToken cancellationToken)
    {
        if (_currentUserService.Role != "SystemAdmin")
        {
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(
                "Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền gửi lại lời mời.");
        }

        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy tổ chức với ID đã cung cấp.");
        }

        var pendingUser = await _context.Users
            .Where(u => u.TenantId == tenant.Id &&
                        !u.EmailConfirmed &&
                        u.UserRoles.Any(r => r.Role.Name == "TenantAdmin"))
            .OrderByDescending(u => u.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (pendingUser == null)
        {
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy lời mời Quản trị viên nào đang chờ xử lý của tổ chức này.");
        }

        var inner = await _mediator.Send(new ResendInvitationCommand(pendingUser.Id), cancellationToken);
        if (inner.IsFailure)
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(inner.Error!);

        return Result<ResendVacantTenantAdminInvitationResultDto>.Success(
            new ResendVacantTenantAdminInvitationResultDto(
                tenant.Id,
                inner.Value!.Email,
                "InvitationResent",
                inner.Value.NewExpiresAt,
                inner.Value.Message));
    }
}

