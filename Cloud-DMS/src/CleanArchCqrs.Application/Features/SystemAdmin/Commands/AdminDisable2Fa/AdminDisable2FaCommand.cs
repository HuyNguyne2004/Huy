using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AdminDisable2Fa;

public sealed record AdminDisable2FaCommand(Guid TargetUserId) : IRequest<Result>;

public sealed class AdminDisable2FaCommandHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IAuthIdentityClient authClient)
    : IRequestHandler<AdminDisable2FaCommand, Result>
{
    public async Task<Result> Handle(AdminDisable2FaCommand request, CancellationToken cancellationToken)
    {
        var userExists = await db.Users.AnyAsync(u => u.Id == request.TargetUserId, cancellationToken);
        if (!userExists)
            return Result.Failure($"User '{request.TargetUserId}' not found.");

        await authClient.CallAsync<object>($"{request.TargetUserId}/2fa/admin-disable", new { }, cancellationToken);

        db.AuditLogs.Add(new AuditLog
        {
            UserId = currentUser.UserId,
            Action = "ADMIN_DISABLE_2FA",
            EntityName = "User",
            EntityId = request.TargetUserId,
            Details = $"SystemAdmin disabled 2FA for user {request.TargetUserId}."
        });
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
