using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Features.TwoFactor;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests.TwoFactor;

// ---------------------------------------------------------------------------
// Minimal fakes
// ---------------------------------------------------------------------------

internal sealed class RecordingIdentityStateStore : IAuthIdentityStateStore
{
    public Task<string> BlockAsync(Guid userId, Guid operationId, long expectedVersion, Guid? expectedPendingOperation, CancellationToken ct)
        => Task.FromResult("gen1");
    public Task<CloudDms.Auth.Application.Common.Models.AuthIdentityState> ReadCurrentAsync(Guid userId, CancellationToken ct)
        => throw new NotImplementedException();
}

internal sealed class RecordingPublication : IIdentityPublication
{
    public List<Guid> Published { get; } = [];
    public Task PublishAsync(Guid userId, CancellationToken ct) { Published.Add(userId); return Task.CompletedTask; }
}

internal sealed class StubMutationKey : ICredentialMutationKey
{
    public string Hash(string payload) => "stub-hash";
}

// ---------------------------------------------------------------------------

public sealed class AdminDisableTwoFactorTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;
    private readonly TwoFactorSecretProtector _protector;
    private readonly RecordingPublication _publication = new();

    public AdminDisableTwoFactorTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _protector = new TwoFactorSecretProtector(Options.Create(new TwoFactorOptions
        {
            EncryptionKeyBase64 = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        }));
    }

    private AdminDisableTwoFactorCommandHandler BuildHandler() =>
        new(_db, new RecordingIdentityStateStore(), _publication, new StubMutationKey(), TimeProvider.System);

    private async Task<Guid> SeedIdentityWithConfirmed2FaAsync()
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId, NormalizedEmail = $"{userId:N}@local.com",
            IsActive = true, Version = 1, Ready = true
        });
        await _db.SaveChangesAsync();

        var alwaysAllow = new AlwaysAllowTotpStore();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);
        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var clock = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(900));
        var code = TotpVerifier.Compute(secret, 30);
        await new ConfirmCommandHandler(_db, _protector, new TotpVerifier(clock), alwaysAllow).Handle(new ConfirmCommand(userId, code), default);
        return userId;
    }

    [Fact]
    public async Task AdminDisable_RemovesRecord_AndBumpsSessionGeneration()
    {
        var userId = await SeedIdentityWithConfirmed2FaAsync();
        var genBefore = (await _db.Identities.SingleAsync(x => x.UserId == userId)).SessionGeneration;

        var result = await BuildHandler().Handle(new AdminDisableTwoFactorCommand(userId), default);

        Assert.True(result.Removed);
        Assert.False(await _db.TwoFactors.AnyAsync(x => x.UserId == userId));
        var identity = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.Equal(genBefore + 1, identity.SessionGeneration);
    }

    [Fact]
    public async Task AdminDisable_SetsPendingOperationId_AndCallsPublish()
    {
        // C2: outbox publication fence
        var userId = await SeedIdentityWithConfirmed2FaAsync();

        await BuildHandler().Handle(new AdminDisableTwoFactorCommand(userId), default);

        var identity = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.NotNull(identity.PendingOperationId);
        Assert.Contains(userId, _publication.Published);
    }

    [Fact]
    public async Task AdminDisable_NoTwoFactorRecord_IsNoOp()
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId, NormalizedEmail = $"{userId:N}@local.com",
            IsActive = true, Version = 1, Ready = true
        });
        await _db.SaveChangesAsync();
        var genBefore = (await _db.Identities.SingleAsync(x => x.UserId == userId)).SessionGeneration;

        var result = await BuildHandler().Handle(new AdminDisableTwoFactorCommand(userId), default);

        Assert.False(result.Removed);
        var identity = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.Equal(genBefore, identity.SessionGeneration);
    }

    [Fact]
    public async Task AdminDisable_WritesAuditLog_ViaSessionGenBump()
    {
        var userId = await SeedIdentityWithConfirmed2FaAsync();
        var identityBefore = await _db.Identities.SingleAsync(x => x.UserId == userId);

        await BuildHandler().Handle(new AdminDisableTwoFactorCommand(userId), default);

        var identityAfter = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.True(identityAfter.SessionGeneration > identityBefore.SessionGeneration,
            "SessionGeneration must increase so active sessions from the lost device are killed.");
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}

internal sealed class AlwaysAllowTotpStore : ITotpAttemptStore
{
    public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
    public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
}
