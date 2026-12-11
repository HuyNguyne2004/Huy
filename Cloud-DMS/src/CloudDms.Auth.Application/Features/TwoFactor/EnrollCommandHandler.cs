using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed class EnrollCommandHandler(IAuthDbContext db, ITwoFactorSecretProtector protector) : IRequestHandler<EnrollCommand, EnrollResult>
{
    public Task<EnrollResult> Handle(EnrollCommand request, CancellationToken ct)
        => db.ExecuteIdentityMutationAsync(request.UserId, async token =>
        {
            var existing = await db.TwoFactors.SingleOrDefaultAsync(x => x.UserId == request.UserId, token);
            // C3: prevent silent re-enrollment overwriting confirmed 2FA without a TOTP code
            if (existing?.IsConfirmed == true)
                throw new InvalidOperationException("two_factor_already_enabled");

            // 20 bytes = 160-bit secret, standard TOTP recommendation.
            var secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(20);
            var encrypted = protector.Protect(secret);

            if (existing is null)
            {
                db.TwoFactors.Add(new AuthTwoFactor
                {
                    UserId = request.UserId,
                    SecretEncrypted = encrypted,
                    IsConfirmed = false,
                    LastUsedStep = 0,
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                // Replace pending enrollment; keep identity stable.
                existing.SecretEncrypted = encrypted;
                existing.IsConfirmed = false;
                existing.ConfirmedAt = null;
                existing.LastUsedStep = 0;
                existing.CreatedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(token);

            var base32 = Base32.Encode(secret);
            var uri = $"otpauth://totp/CloudDMS:{request.UserId}?secret={base32}&issuer=CloudDMS&digits=6&period=30&algorithm=SHA1";
            return new EnrollResult(base32, uri);
        }, ct);
}
