using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.TwoFactor;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Login;

public sealed class VerifyTwoFactorCommandHandler(
    IAuthDbContext db,
    IPendingTokenStore pendingTokens,
    ITotpAttemptStore totpAttempts,
    ITotpVerifier verifier,
    ITwoFactorSecretProtector protector,
    IAuthIdentityStateStore identityStore,
    IAuthSessionService sessions) : IRequestHandler<VerifyTwoFactorCommand, SessionTokens>
{
    public async Task<SessionTokens> Handle(VerifyTwoFactorCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PendingToken) || string.IsNullOrWhiteSpace(request.TotpCode))
            throw new InvalidLoginException();

        var userId = await pendingTokens.ConsumeAsync(request.PendingToken, ct);
        if (userId is null) throw new InvalidLoginException();

        var totpState = await totpAttempts.GetAsync(userId.Value, ct);
        if (!totpState.Allowed) throw new LoginLockedException(0);

        var twoFactor = await db.TwoFactors.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId.Value && x.IsConfirmed, ct);
        if (twoFactor is null)
        {
            await totpAttempts.CompleteAsync(userId.Value, false, ct);
            throw new InvalidLoginException();
        }

        var secret = protector.Unprotect(twoFactor.SecretEncrypted);
        if (!verifier.Verify(secret, request.TotpCode, twoFactor.LastUsedStep, out var usedStep))
        {
            var after = await totpAttempts.CompleteAsync(userId.Value, false, ct);
            if (!after.Allowed) throw new LoginLockedException(0);
            throw new InvalidLoginException();
        }

        // Update last-used step to prevent replay.
        var record = await db.TwoFactors.SingleAsync(x => x.UserId == userId.Value, ct);
        record.LastUsedStep = usedStep;
        await db.SaveChangesAsync(ct);

        await totpAttempts.CompleteAsync(userId.Value, true, ct);

        var identity = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId.Value, ct);
        if (identity is null || !identity.IsActive) throw new InvalidLoginException();
        var expected = await identityStore.ReadCurrentAsync(userId.Value, ct);
        return await sessions.CreateAsync(userId.Value, expected, twoFactorSatisfied: true, ct);
    }
}
