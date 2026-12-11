using CleanArchCqrs.Application.Common.Interfaces;
using MediatR;

namespace CleanArchCqrs.Application.Users.Queries.GetMeSecurityStatus;

public sealed record GetMeSecurityStatusQuery : IRequest<MeSecurityStatusDto?>;

public sealed record MeSecurityStatusDto(bool HasPassword, bool TwoFactorEnabled);

public sealed class GetMeSecurityStatusQueryHandler(ICurrentUserService currentUser, IAuthIdentityClient authClient)
    : IRequestHandler<GetMeSecurityStatusQuery, MeSecurityStatusDto?>
{
    public async Task<MeSecurityStatusDto?> Handle(GetMeSecurityStatusQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
            return null;

        var result = await authClient.CallAsync<MeSecurityStatusDto>(
            $"{userId}/security-status",
            new { },
            cancellationToken);

        return result;
    }
}
