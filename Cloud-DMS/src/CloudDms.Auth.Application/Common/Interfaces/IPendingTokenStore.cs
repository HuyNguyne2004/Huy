namespace CloudDms.Auth.Application.Common.Interfaces;

public interface IPendingTokenStore
{
    /// <summary>Store a pending-login token that maps to userId, TTL 5 minutes.</summary>
    Task StoreAsync(string token, Guid userId, CancellationToken ct);
    /// <summary>Atomically consume (get + delete) the token. Returns null if not found or expired.</summary>
    Task<Guid?> ConsumeAsync(string token, CancellationToken ct);
}
