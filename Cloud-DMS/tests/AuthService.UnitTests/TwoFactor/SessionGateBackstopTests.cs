using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Application.Features.TwoFactor;
using CloudDms.Auth.Infrastructure.Security;
using CloudDms.Auth.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests.TwoFactor;

/// <summary>
/// Uses the REAL AuthSessionService to prove the backstop in CreateCoreAsync fires.
/// These tests would stay green with a fake IAuthSessionService even if the backstop were removed.
/// </summary>
public sealed class SessionGateBackstopTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;
    private readonly TwoFactorSecretProtector _protector;
    private readonly FakeClock _clock = new(DateTimeOffset.UnixEpoch.AddSeconds(900));

    public SessionGateBackstopTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _protector = new TwoFactorSecretProtector(Options.Create(new TwoFactorOptions
        {
            EncryptionKeyBase64 = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        }));
    }

    private AuthSessionService BuildService()
    {
        var stateStore = new FakeSessionStateStore();
        var identityStore = new FakeIdentityStateStore();
        var issuer = new FakeTokenIssuer();
        return new AuthSessionService(_db, stateStore, issuer, TimeProvider.System, identityStore);
    }

    private async Task<Guid> SeedIdentityAsync()
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId, NormalizedEmail = $"{userId:N}@gatetest.local",
            IsActive = true, Ready = true, Version = 1
        });
        await _db.SaveChangesAsync();
        return userId;
    }

    private async Task ConfirmTwoFactorAsync(Guid userId)
    {
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);
        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var code = TotpVerifier.Compute(secret, 30);
        var verifier = new TotpVerifier(_clock);
        await new ConfirmCommandHandler(_db, _protector, verifier, new AlwaysAllowTotpStore()).Handle(new ConfirmCommand(userId, code), default);
    }

    [Fact]
    public async Task CreateCoreAsync_ConfirmedTwoFactor_WithoutFlag_Throws()
    {
        var userId = await SeedIdentityAsync();
        await ConfirmTwoFactorAsync(userId);
        var svc = BuildService();
        var expected = new AuthIdentityState(userId, true, true, 1);
        // twoFactorSatisfied defaults to false → backstop must throw.
        await Assert.ThrowsAsync<SecurityUnavailableException>(() =>
            svc.CreateAsync(userId, expected, twoFactorSatisfied: false, default));
    }

    [Fact]
    public async Task CreateCoreAsync_ConfirmedTwoFactor_WithFlag_Succeeds()
    {
        var userId = await SeedIdentityAsync();
        await ConfirmTwoFactorAsync(userId);
        var svc = BuildService();
        var expected = new AuthIdentityState(userId, true, true, 1);
        // twoFactorSatisfied = true → backstop passes, session created.
        var tokens = await svc.CreateAsync(userId, expected, twoFactorSatisfied: true, default);
        Assert.Equal(userId, tokens.UserId);
    }

    [Fact]
    public async Task CreateCoreAsync_NoTwoFactorRecord_SucceedsWithoutFlag()
    {
        var userId = await SeedIdentityAsync();
        // No 2FA enrollment at all.
        var svc = BuildService();
        var expected = new AuthIdentityState(userId, true, true, 1);
        var tokens = await svc.CreateAsync(userId, expected, twoFactorSatisfied: false, default);
        Assert.Equal(userId, tokens.UserId);
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }

    // ---- minimal fakes ----
    private sealed class FakeSessionStateStore : ISessionStateStore
    {
        public Task BlockAsync(Guid sessionId, Guid operationId, CancellationToken ct) => Task.CompletedTask;
        public Task<SessionBlockResult> BlockAsync(SessionBlockContext context, CancellationToken ct) =>
            Task.FromResult(new SessionBlockResult(true, false, true) { Generation = "g1" });
        public Task PublishAsync(SessionState state, CancellationToken ct) => Task.CompletedTask;
        public Task ConfirmAsync(SessionState state, CancellationToken ct) => Task.CompletedTask;
        public Task ReblockAsync(SessionState state, CancellationToken ct) => Task.CompletedTask;
    }
    private sealed class FakeIdentityStateStore : IAuthIdentityStateStore
    {
        public Task<AuthIdentityState> ReadCurrentAsync(Guid user, CancellationToken ct) =>
            Task.FromResult(new AuthIdentityState(user, true, true, 1));
        public Task<string> BlockAsync(Guid user, Guid op, long ver, Guid? pending, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class FakeTokenIssuer : IAccessTokenIssuer
    {
        public AccessTokenResult Issue(Guid userId, Guid sessionId, DateTimeOffset now) =>
            new("fake-access-token", now.AddMinutes(5));
    }
}
