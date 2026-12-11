using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Users.Commands.UpdateMe;

public sealed class UpdateMeCommandHandler(IApplicationDbContext db, ICurrentUserService currentUser)
    : IRequestHandler<UpdateMeCommand, Result>
{
    public async Task<Result> Handle(UpdateMeCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
            return Result.Failure("Unauthorized");

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, cancellationToken);
        if (user is null)
            return Result.Failure("User not found");

        user.UpdateProfile(
            request.FirstName.Trim(),
            request.LastName.Trim(),
            string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
            Normalize(request.JobTitle),
            Normalize(request.Location),
            Normalize(request.Timezone));

        db.AuditLogs.Add(new CleanArchCqrs.Domain.Entities.AuditLog { TenantId = user.TenantId,
            DepartmentId = user.DepartmentId, UserId = user.Id, EntityName = "User", EntityId = user.Id,
            Action = "UpdateOwnProfile", Details = "Updated personal display/contact fields." });

        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
