using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.TwoFactor;

/// <summary>
/// SystemAdmin disables 2FA on behalf of user (e.g., lost device).
/// Must bump SessionGeneration so live sessions from that device are killed.
/// </summary>
public sealed class AdminDisableTwoFactorCommandHandler(
    IAuthDbContext db,
    IAuthIdentityStateStore states,
    IIdentityPublication publication,
    ICredentialMutationKey key,
    TimeProvider time)
    : IRequestHandler<AdminDisableTwoFactorCommand, AdminDisableTwoFactorResult>
{
    public Task<AdminDisableTwoFactorResult> Handle(AdminDisableTwoFactorCommand request, CancellationToken ct)
        => db.ExecuteIdentityMutationAsync(request.UserId, async token =>
        {
            var record = await db.TwoFactors.SingleOrDefaultAsync(x => x.UserId == request.UserId, token);
            if (record is null)
                return new AdminDisableTwoFactorResult(false);

            db.TwoFactors.Remove(record);

            var identity = await db.Identities.SingleOrDefaultAsync(x => x.UserId == request.UserId, token)
                ?? throw new KeyNotFoundException();

            // C2: publish outbox so Redis snapshot is updated with new SessionGeneration
            if (identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            var operationId = Guid.NewGuid();
            var hash = key.Hash("admin-disable-2fa:" + JsonSerializer.Serialize(new { request.UserId, operationId }));
            var generation = await states.BlockAsync(identity.UserId, operationId, identity.Version, null, token);
            identity.SessionGeneration = checked(identity.SessionGeneration + 1);
            identity.PendingOperationId = operationId;
            db.OutboxMessages.Add(new AuthOutboxMessage
            {
                OperationId = operationId, UserId = identity.UserId,
                Kind = "IdentityProvisioned", Version = identity.Version, PayloadHash = hash,
                Result = string.Empty, CreatedAt = time.GetUtcNow(),
                Payload = JsonSerializer.Serialize(new
                {
                    schemaVersion = 1, userId = identity.UserId.ToString("N"), active = identity.IsActive,
                    ready = identity.Ready, identityVersion = identity.Version,
                    sessionGeneration = identity.SessionGeneration, complete = true,
                    generation, operationId = operationId.ToString("N")
                })
            });
            await db.SaveChangesAsync(token);
            // Best-effort synchronous Redis update; outbox worker catches failures.
            try { await publication.PublishAsync(identity.UserId, token); } catch { /* intentional */ }
            return new AdminDisableTwoFactorResult(true);
        }, ct);
}
