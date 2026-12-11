namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IPasswordChangeAttemptStore
{
    Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct);
    Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct);
}
