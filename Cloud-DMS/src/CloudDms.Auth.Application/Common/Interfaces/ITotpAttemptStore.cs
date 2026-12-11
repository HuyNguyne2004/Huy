namespace CloudDms.Auth.Application.Common.Interfaces;
public interface ITotpAttemptStore
{
    Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct);
    Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct);
}

public record TotpAttemptState(bool Allowed, int Count, DateTimeOffset? LockedUntil);
