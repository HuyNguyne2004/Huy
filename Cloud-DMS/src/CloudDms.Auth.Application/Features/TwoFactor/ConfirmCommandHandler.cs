using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed class ConfirmCommandHandler(
    IAuthDbContext db,
    ITwoFactorSecretProtector protector,
    ITotpVerifier verifier,
    ITotpAttemptStore attempts)
    : IRequestHandler<ConfirmCommand, ConfirmResult>
{
    public async Task<ConfirmResult> Handle(ConfirmCommand request, CancellationToken ct)
    {
        // I4: check attempt counter before consuming TOTP code
        var state = await attempts.GetAsync(request.UserId, ct);
        if (!state.Allowed) return new ConfirmResult(false, "locked");

        var record = await db.TwoFactors.SingleOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (record is null) return new ConfirmResult(false);

        var secret = protector.Unprotect(record.SecretEncrypted);
        var valid = verifier.Verify(secret, request.Code, record.LastUsedStep, out var usedStep);
        await attempts.CompleteAsync(request.UserId, valid, ct);
        if (!valid) return new ConfirmResult(false);

        record.IsConfirmed = true;
        record.ConfirmedAt = DateTime.UtcNow;
        record.LastUsedStep = usedStep;
        await db.SaveChangesAsync(ct);
        return new ConfirmResult(true);
    }
}
