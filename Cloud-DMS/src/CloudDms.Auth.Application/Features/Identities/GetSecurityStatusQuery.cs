using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Identities;

public sealed record GetSecurityStatusQuery(Guid UserId) : IRequest<SecurityStatusResult>;
public sealed record SecurityStatusResult(bool HasPassword, bool TwoFactorEnabled);

public sealed class GetSecurityStatusQueryHandler(IAuthDbContext db) : IRequestHandler<GetSecurityStatusQuery, SecurityStatusResult>
{
    public async Task<SecurityStatusResult> Handle(GetSecurityStatusQuery request, CancellationToken ct)
    {
        var identity = await db.Identities
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.UserId == request.UserId, ct);

        var twoFactor = await db.TwoFactors
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.UserId == request.UserId, ct);

        return new SecurityStatusResult(
            HasPassword: identity?.PasswordHash is not null,
            TwoFactorEnabled: twoFactor?.IsConfirmed == true);
    }
}
