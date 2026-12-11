using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
namespace CloudDms.Auth.Infrastructure.Security;
// Reuses the same complete-totp Lua script with a separate key namespace (pwd:attempts:).
public sealed class RedisPasswordChangeAttemptStore(ISecurityRedis redis) : IPasswordChangeAttemptStore
{
    public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) => ExecuteAsync(userId, "get", ct);
    public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct) => ExecuteAsync(userId, valid ? "true" : "false", ct);
    private async Task<TotpAttemptState> ExecuteAsync(Guid userId, string mode, CancellationToken ct)
    {
        var raw = await redis.ExecuteAsync("complete-totp", [$"pwd:attempts:{userId:N}"], [mode], ct);
        try
        {
            using var document = JsonDocument.Parse(raw); var value = document.RootElement;
            var allowed = value.GetProperty("allowed").GetBoolean();
            var count = value.GetProperty("count").GetInt32();
            var locked = value.GetProperty("lockedUntil");
            if (count < 0 || count > 5) throw new SecurityUnavailableException();
            var until = locked.ValueKind == JsonValueKind.Null ? (DateTimeOffset?)null
                : DateTimeOffset.FromUnixTimeMilliseconds(locked.GetInt64());
            return new TotpAttemptState(allowed, count, until);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            throw new SecurityUnavailableException();
        }
    }
}
