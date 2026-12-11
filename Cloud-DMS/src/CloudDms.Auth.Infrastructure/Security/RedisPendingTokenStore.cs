using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
namespace CloudDms.Auth.Infrastructure.Security;

public sealed class RedisPendingTokenStore(ISecurityRedis redis) : IPendingTokenStore
{
    private const int TtlSeconds = 300; // 5 minutes

    public async Task StoreAsync(string token, Guid userId, CancellationToken ct)
    {
        var key = $"pending:{token}";
        var result = await redis.ExecuteAsync("pending-token", [key], ["set", userId.ToString("N"), TtlSeconds.ToString()], ct);
        if (result != "ok") throw new SecurityUnavailableException();
    }

    public async Task<Guid?> ConsumeAsync(string token, CancellationToken ct)
    {
        var key = $"pending:{token}";
        var result = await redis.ExecuteAsync("pending-token", [key], ["consume"], ct);
        if (string.IsNullOrEmpty(result)) return null;
        return Guid.TryParseExact(result, "N", out var userId) ? userId : null;
    }
}
