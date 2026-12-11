using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed class DisableCommandHandler(
    IAuthDbContext db,
    ITwoFactorSecretProtector protector,
    ITotpVerifier verifier,
    ITotpAttemptStore attempts)
    : IRequestHandler<DisableCommand, DisableResult>
{
    public async Task<DisableResult> Handle(DisableCommand request, CancellationToken ct)
    {
        // I4: check attempt counter before consuming TOTP code
        var state = await attempts.GetAsync(request.UserId, ct);
        if (!state.Allowed) return new DisableResult(false, "locked");

        var record = await db.TwoFactors.SingleOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (record is null) return new DisableResult(false);
        if (!record.IsConfirmed) return new DisableResult(false);

        var secret = protector.Unprotect(record.SecretEncrypted);
        var valid = verifier.Verify(secret, request.Code, record.LastUsedStep, out _);
        await attempts.CompleteAsync(request.UserId, valid, ct);
        if (!valid)
            return new DisableResult(false);

        db.TwoFactors.Remove(record);
        await db.SaveChangesAsync(ct);
        return new DisableResult(true);
    }
}
