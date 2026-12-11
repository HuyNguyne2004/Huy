using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Password;

public sealed class ChangePasswordCommandHandler(
    IAuthDbContext db,
    IPasswordHasher passwords,
    IAuthIdentityStateStore states,
    IIdentityPublication publication,
    ICredentialMutationKey key,
    IPasswordChangeAttemptStore attempts,
    TimeProvider time)
    : IRequestHandler<ChangePasswordCommand, ChangePasswordResult>
{
    public Task<ChangePasswordResult> Handle(ChangePasswordCommand request, CancellationToken ct)
        => db.ExecuteIdentityMutationAsync(request.UserId, async token =>
        {
            // Enforce password policy (8–20 chars, <= 72 UTF-8 bytes for BCrypt)
            if (string.IsNullOrEmpty(request.NewPassword)
                || request.NewPassword.Length is < 8 or > 20
                || System.Text.Encoding.UTF8.GetByteCount(request.NewPassword) > 72)
                return new ChangePasswordResult("password_policy");

            // I2: check attempt counter before verifying current password
            var state = await attempts.GetAsync(request.UserId, token);
            if (!state.Allowed) throw new LoginLockedException(state.LockedUntil.HasValue
                ? (int)Math.Ceiling((state.LockedUntil.Value - time.GetUtcNow()).TotalSeconds)
                : 900);

            var identity = await db.Identities.SingleOrDefaultAsync(x => x.UserId == request.UserId, token)
                ?? throw new KeyNotFoundException();

            if (identity.PasswordHash is null)
                return new ChangePasswordResult("identity_no_password");

            var valid = passwords.Verify(request.CurrentPassword, identity.PasswordHash);
            await attempts.CompleteAsync(request.UserId, valid, token);
            if (!valid)
                return new ChangePasswordResult("password_mismatch");

            // C2: mirror ResetIdentityPasswordCommandHandler outbox pattern so Redis snapshot is updated
            if (identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            var operationId = Guid.NewGuid();
            var hash = key.Hash("credential-change:" + JsonSerializer.Serialize(new { request.UserId, operationId }));
            var generation = await states.BlockAsync(identity.UserId, operationId, identity.Version, null, token);
            identity.PasswordHash = passwords.Hash(request.NewPassword);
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
            return new ChangePasswordResult(null);
        }, ct);
}
