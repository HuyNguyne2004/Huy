using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation;

/// <summary>
/// Legacy adapter: delegates to the unified <see cref="CancelInvitationCommand"/> which has
/// coordinator sync, Auth deactivation and quota reclamation.
/// </summary>
public sealed class CancelVacantTenantAdminInvitationCommandHandler : IRequestHandler<CancelVacantTenantAdminInvitationCommand, Result<CancelVacantTenantAdminInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ISender _mediator;

    public CancelVacantTenantAdminInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ISender mediator)
    {
        _context = context;
        _currentUserService = currentUserService;
        _mediator = mediator;
    }

    public async Task<Result<CancelVacantTenantAdminInvitationResultDto>> Handle(
        CancelVacantTenantAdminInvitationCommand request, CancellationToken cancellationToken)
    {
        if (_currentUserService.Role != "SystemAdmin")
        {
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(
                "Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền hủy lời mời.");
        }

        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy tổ chức với ID đã cung cấp.");
        }

        var pendingUser = await _context.Users
            .Where(u => u.TenantId == tenant.Id &&
                        (!u.EmailConfirmed || !u.IsActive) &&
                        u.UserRoles.Any(r => r.Role.Name == "TenantAdmin"))
            .OrderByDescending(u => u.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (pendingUser == null)
        {
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy lời mời Quản trị viên nào đang chờ xử lý của tổ chức này.");
        }

        var inner = await _mediator.Send(new CancelInvitationCommand(pendingUser.Id), cancellationToken);
        if (inner.IsFailure)
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(inner.Error!);

        return Result<CancelVacantTenantAdminInvitationResultDto>.Success(
            new CancelVacantTenantAdminInvitationResultDto(
                tenant.Id,
                inner.Value!.Message));
    }
}

