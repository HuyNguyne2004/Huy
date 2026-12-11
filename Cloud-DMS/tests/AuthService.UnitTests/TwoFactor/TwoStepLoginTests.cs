using System.Security.Cryptography;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Login;
using CloudDms.Auth.Application.Features.TwoFactor;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using CloudDms.Auth.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests.TwoFactor;

public sealed class TwoStepLoginTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;
    private readonly BCryptPasswordHasher _hasher = new(10);
    private readonly LoginPasswordPolicy _policy;
    private readonly LoginEmailKey _keys = new(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    private readonly TwoFactorSecretProtector _protector;
    private readonly FakeClock _clock = new(DateTimeOffset.UnixEpoch.AddSeconds(900)); // step=30

    // Controllable fakes
    private readonly FakeAttempts _loginAttempts = new();
    private readonly FakeIdentities _identities = new();
    private readonly FakeSessionService _sessions = new();
    private readonly FakeTotpAttempts _totpAttempts = new();
    private readonly InMemoryPendingStore _pendingStore = new();

    private TotpVerifier Verifier => new(_clock);

    public TwoStepLoginTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _policy = new(_hasher.Hash("dummy-password"));
        _protector = new TwoFactorSecretProtector(Options.Create(new TwoFactorOptions
        {
            EncryptionKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        }));
    }

    private LoginCommandHandler LoginHandler() =>
        new(_db, _loginAttempts, _identities, _sessions, _hasher, _keys, _policy, _pendingStore, _totpAttempts);

    private VerifyTwoFactorCommandHandler VerifyHandler() =>
        new(_db, _pendingStore, _totpAttempts, Verifier, _protector, _identities, _sessions);

    private async Task<Guid> SeedAsync(bool enrollAndConfirm2Fa = false)
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId, NormalizedEmail = $"{userId:N}@EXAMPLE.TEST".ToUpperInvariant(),
            IsActive = true, Ready = true, Version = 1,
            PasswordHash = _hasher.Hash("correct-password")
        });
        await _db.SaveChangesAsync();
        _identities.State = new AuthIdentityState(userId, true, true, 1);
        if (enrollAndConfirm2Fa)
        {
            await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);
            var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
            var secret = _protector.Unprotect(record.SecretEncrypted);
            var code = TotpVerifier.Compute(secret, 30);
            await new ConfirmCommandHandler(_db, _protector, Verifier, new AlwaysAllowTotpStore()).Handle(new ConfirmCommand(userId, code), default);
        }
        return userId;
    }

    [Fact]
    public async Task Login_IdentityWithoutTwoFactor_StaysOneStep()
    {
        var userId = await SeedAsync(false);
        var result = await LoginHandler().Handle(new LoginCommand($"{userId:N}@example.test", "correct-password"), default);
        Assert.True(result.IsCompleted);
        Assert.Equal(1, _sessions.Created);
    }

    [Fact]
    public async Task Login_ConfirmedTwoFactor_ReturnsPendingToken_AndCreatesNoSession()
    {
        var userId = await SeedAsync(true);
        var result = await LoginHandler().Handle(new LoginCommand($"{userId:N}@example.test", "correct-password"), default);
        Assert.False(result.IsCompleted);
        Assert.NotNull(result.PendingToken);
        Assert.Equal(0, _sessions.Created);
    }

    [Fact]
    public async Task Login_UnconfirmedTwoFactor_StaysOneStep()
    {
        var userId = await SeedAsync(false);
        // Enroll but do NOT confirm.
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);
        var result = await LoginHandler().Handle(new LoginCommand($"{userId:N}@example.test", "correct-password"), default);
        Assert.True(result.IsCompleted);
        Assert.Equal(1, _sessions.Created);
    }

    [Fact]
    public async Task VerifyTwoFactor_ValidCode_CreatesSessionAndConsumesPendingToken()
    {
        var userId = await SeedAsync(true);
        var loginResult = await LoginHandler().Handle(new LoginCommand($"{userId:N}@example.test", "correct-password"), default);
        Assert.False(loginResult.IsCompleted);
        var pendingToken = loginResult.PendingToken!;

        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        // Use a different step than confirm used (step 31 = 930s).
        var clock2 = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(930));
        var code = TotpVerifier.Compute(secret, 31);
        var verifyHandler = new VerifyTwoFactorCommandHandler(_db, _pendingStore, _totpAttempts, new TotpVerifier(clock2), _protector, _identities, _sessions);
        var tokens = await verifyHandler.Handle(new VerifyTwoFactorCommand(pendingToken, code), default);
        Assert.NotNull(tokens);
        Assert.Equal(1, _sessions.Created);

        // Calling again with the same pending token must fail (token was consumed).
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            verifyHandler.Handle(new VerifyTwoFactorCommand(pendingToken, code), default));
    }

    [Fact]
    public async Task VerifyTwoFactor_WrongCode_IncrementsTotpCounter_NoSession()
    {
        var userId = await SeedAsync(true);
        var loginResult = await LoginHandler().Handle(new LoginCommand($"{userId:N}@example.test", "correct-password"), default);
        var pendingToken = loginResult.PendingToken!;

        // Re-store the same token (simulate re-login) so ConsumeAsync succeeds then fails verify.
        await _pendingStore.StoreAsync(pendingToken, userId, default);
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            VerifyHandler().Handle(new VerifyTwoFactorCommand(pendingToken, "000000"), default));
        Assert.Equal(0, _sessions.Created);
        Assert.Equal(1, _totpAttempts.FailCount); // wrong code on verify
    }

    [Fact]
    public async Task VerifyTwoFactor_ExpiredPendingToken_Rejected()
    {
        await SeedAsync(true);
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            VerifyHandler().Handle(new VerifyTwoFactorCommand("nonexistent-token", "123456"), default));
        Assert.Equal(0, _sessions.Created);
    }

    [Fact]
    public async Task VerifyTwoFactor_ExhaustedAttempts_InvalidatesPendingToken()
    {
        // Part 1: locked TOTP at login time → LoginLockedException, no pending token issued.
        var userId = await SeedAsync(true);
        _totpAttempts.Locked = true;
        await Assert.ThrowsAsync<LoginLockedException>(() =>
            LoginHandler().Handle(new LoginCommand($"{userId:N}@example.test", "correct-password"), default));
        Assert.Equal(0, _sessions.Created);

        // Part 2: get a pending token while unlocked, then lock TOTP → verify must reject.
        _totpAttempts.Locked = false;
        var userId2 = await SeedAsync(true);
        var r2 = await LoginHandler().Handle(new LoginCommand($"{userId2:N}@example.test", "correct-password"), default);
        Assert.False(r2.IsCompleted);
        _totpAttempts.Locked = true;
        await Assert.ThrowsAsync<LoginLockedException>(() =>
            VerifyHandler().Handle(new VerifyTwoFactorCommand(r2.PendingToken!, "000000"), default));
        Assert.Equal(0, _sessions.Created);
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }

    // ---- fakes ----
    private sealed class FakeAttempts : ILoginAttemptStore
    {
        public Task<LoginAttemptState> GetAsync(string key, CancellationToken ct) => Task.FromResult(new LoginAttemptState(true, 0, null));
        public Task<LoginAttemptState> CompleteAsync(string key, bool valid, CancellationToken ct) => GetAsync(key, ct);
    }
    private sealed class FakeIdentities : IAuthIdentityStateStore
    {
        public AuthIdentityState? State;
        public Task<AuthIdentityState> ReadCurrentAsync(Guid user, CancellationToken ct) =>
            Task.FromResult(State ?? new AuthIdentityState(user, true, true, 1));
        public Task<string> BlockAsync(Guid user, Guid op, long ver, Guid? pending, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class FakeSessionService : IAuthSessionService
    {
        public int Created;
        public Task<SessionTokens> CreateAsync(Guid user, CancellationToken ct) { Created++; return Task.FromResult(Tokens(user)); }
        public Task<SessionTokens> CreateAsync(Guid user, AuthIdentityState expected, CancellationToken ct) { Created++; return Task.FromResult(Tokens(user)); }
        public Task<SessionTokens> CreateAsync(Guid user, AuthIdentityState expected, bool twoFactorSatisfied, CancellationToken ct) { Created++; return Task.FromResult(Tokens(user)); }
        public Task<SessionTokens> RotateAsync(string r, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeAsync(string r, CancellationToken ct) => throw new NotSupportedException();
        private static SessionTokens Tokens(Guid user) => new(new("token", DateTimeOffset.UtcNow.AddMinutes(5)), "refresh", DateTimeOffset.UtcNow.AddDays(7)) { UserId = user };
    }
    private sealed class FakeTotpAttempts : ITotpAttemptStore
    {
        public bool Locked;
        public int FailCount;
        public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult(new TotpAttemptState(!Locked, 0, Locked ? DateTimeOffset.UtcNow.AddMinutes(5) : null));
        public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct)
        {
            if (!valid) FailCount++;
            return GetAsync(userId, ct);
        }
    }
    private sealed class InMemoryPendingStore : IPendingTokenStore
    {
        private readonly Dictionary<string, Guid> _store = new(StringComparer.Ordinal);
        public Task StoreAsync(string token, Guid userId, CancellationToken ct) { _store[token] = userId; return Task.CompletedTask; }
        public Task<Guid?> ConsumeAsync(string token, CancellationToken ct)
        {
            if (_store.TryGetValue(token, out var userId)) { _store.Remove(token); return Task.FromResult<Guid?>(userId); }
            return Task.FromResult<Guid?>(null);
        }
    }
}
