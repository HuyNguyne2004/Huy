using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Infrastructure.Security;
using Xunit;

namespace AuthService.UnitTests.TwoFactor;

/// <summary>
/// Unit tests for RedisTotpAttemptStore using a dictionary-backed fake.
/// The fake mirrors complete-totp.lua: limit=5, window=900s, success never deletes key.
/// </summary>
public sealed class TotpAttemptStoreTests
{
    // ── in-memory fake ──────────────────────────────────────────────────────────
    private sealed class FakeSecurityRedis : ISecurityRedis
    {
        private const int Limit = 5;
        private const long WindowMs = 900_000;
        private readonly Dictionary<string, (int Count, long LockedUntil)> _store = new();
        public long NowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
        {
            if (scriptName != "complete-totp") throw new InvalidOperationException("unexpected script");
            var key = keys[0];
            var mode = args[0];
            var (count, lockedUntil) = _store.TryGetValue(key, out var s) ? s : (0, 0L);

            // Lockout expired: reset.
            if (lockedUntil > 0 && lockedUntil <= NowMs) { count = 0; lockedUntil = 0; }

            // While locked: return without touching TTL.
            if (lockedUntil > NowMs) return Ok(false, count, lockedUntil);

            if (mode == "get") return Ok(true, count, 0);

            if (mode == "true")
            {
                // success: keep state, do not delete key.
                _store[key] = (count, lockedUntil);
                return Ok(true, count, 0);
            }

            if (mode != "false") return Task.FromResult("{}");

            count++;
            if (count >= Limit)
            {
                lockedUntil = NowMs + WindowMs;
                _store[key] = (count, lockedUntil);
                return Ok(false, count, lockedUntil);
            }
            _store[key] = (count, 0);
            return Ok(true, count, 0);
        }

        private static Task<string> Ok(bool allowed, int count, long lockedUntil) =>
            Task.FromResult(JsonSerializer.Serialize(new
            {
                allowed,
                count,
                lockedUntil = lockedUntil > 0 ? (object)lockedUntil : null
            }));
    }

    private sealed class FailingRedis : ISecurityRedis
    {
        public Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
            => Task.FromException<string>(new SecurityUnavailableException());
    }

    private static RedisTotpAttemptStore Store(ISecurityRedis redis) => new(redis);

    // ── tests ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Counter_KeyedByUserId_NotByEmail()
    {
        var fake = new FakeSecurityRedis();
        var store = Store(fake);
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();

        // fail once for user1
        await store.CompleteAsync(user1, false, default);

        var state1 = await store.GetAsync(user1, default);
        var state2 = await store.GetAsync(user2, default);

        Assert.Equal(1, state1.Count);
        Assert.Equal(0, state2.Count);  // different userId = separate counter
    }

    [Fact]
    public async Task ReissuingPendingToken_DoesNotResetCounter()
    {
        // Fail 3 times, then simulate a new pendingToken (success on password step),
        // then continue failing. Count must NOT reset to 0.
        var fake = new FakeSecurityRedis();
        var store = Store(fake);
        var user = Guid.NewGuid();

        for (var i = 0; i < 3; i++) await store.CompleteAsync(user, false, default);
        var before = await store.GetAsync(user, default);
        Assert.Equal(3, before.Count);

        // Simulate pendingToken reissue (password step success) — must not reset.
        await store.CompleteAsync(user, true, default);

        // Continue failing — count must start from 3, not 0.
        await store.CompleteAsync(user, false, default);
        var after = await store.GetAsync(user, default);
        Assert.True(after.Count >= 4, $"Expected count >= 4, got {after.Count}");
    }

    [Fact]
    public async Task SuccessfulPasswordStep_DoesNotResetTotpCounter()
    {
        // This is the critical difference from complete-login.lua (which DELs on success).
        var fake = new FakeSecurityRedis();
        var store = Store(fake);
        var user = Guid.NewGuid();

        await store.CompleteAsync(user, false, default);
        await store.CompleteAsync(user, false, default);

        // Password step succeeds — TOTP counter must survive.
        await store.CompleteAsync(user, true, default);

        var state = await store.GetAsync(user, default);
        Assert.Equal(2, state.Count);
    }

    [Fact]
    public async Task ExhaustedAttempts_LocksIdentityForWindow()
    {
        var fake = new FakeSecurityRedis();
        var store = Store(fake);
        var user = Guid.NewGuid();

        TotpAttemptState? last = null;
        for (var i = 0; i < 5; i++) last = await store.CompleteAsync(user, false, default);

        Assert.NotNull(last);
        Assert.False(last!.Allowed);
        Assert.NotNull(last.LockedUntil);
        Assert.True(last.LockedUntil > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AlreadyLocked_DoesNotExtendWindow()
    {
        var fake = new FakeSecurityRedis();
        var store = Store(fake);
        var user = Guid.NewGuid();

        // Exhaust attempts to lock.
        for (var i = 0; i < 5; i++) await store.CompleteAsync(user, false, default);
        var firstLock = await store.GetAsync(user, default);
        Assert.NotNull(firstLock.LockedUntil);

        // Attempt again while locked — LockedUntil must not change.
        var secondAttempt = await store.CompleteAsync(user, false, default);
        Assert.Equal(firstLock.LockedUntil, secondAttempt.LockedUntil);
        Assert.Equal(firstLock.Count, secondAttempt.Count);
    }

    [Fact]
    public async Task RedisFailure_FailsClosed()
    {
        var store = Store(new FailingRedis());
        await Assert.ThrowsAsync<SecurityUnavailableException>(() =>
            store.CompleteAsync(Guid.NewGuid(), false, default));
    }
}
