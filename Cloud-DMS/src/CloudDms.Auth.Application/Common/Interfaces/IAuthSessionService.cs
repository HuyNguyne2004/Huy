using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IAuthSessionService
{
    Task<SessionTokens> CreateAsync(Guid userId, CancellationToken ct);
    // Legacy implementers remain source-compatible but cannot silently bypass a password proof.
    Task<SessionTokens> CreateAsync(Guid userId, AuthIdentityState expectedIdentity, CancellationToken ct) =>
        throw new CloudDms.Auth.Application.Common.Exceptions.SecurityUnavailableException();
    // Called only after TOTP verification; default impl throws so any path that skips TOTP fails closed.
    Task<SessionTokens> CreateAsync(Guid userId, AuthIdentityState expectedIdentity, bool twoFactorSatisfied, CancellationToken ct) =>
        throw new CloudDms.Auth.Application.Common.Exceptions.SecurityUnavailableException();
    Task<SessionTokens> RotateAsync(string refreshToken, CancellationToken ct);
    Task RevokeAsync(string refreshToken, CancellationToken ct);
}
