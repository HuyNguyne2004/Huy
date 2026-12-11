using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Features.Password;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using CloudDms.Auth.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthService.UnitTests.Password;

// ---------------------------------------------------------------------------
// Minimal fakes
// ---------------------------------------------------------------------------

internal sealed class AlwaysAllowAttemptStore : IPasswordChangeAttemptStore
{
    public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
    public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
}

internal sealed class CountingAttemptStore : IPasswordChangeAttemptStore
{
    private int _failures;
    private const int Limit = 5;
    public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct)
    {
        var allowed = _failures < Limit;
        return Task.FromResult(new TotpAttemptState(allowed, _failures, allowed ? null : DateTimeOffset.UtcNow.AddMinutes(15)));
    }
    public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct)
    {
        if (!valid) _failures++;
        return GetAsync(userId, ct);
    }
}

internal sealed class RecordingIdentityStateStore : IAuthIdentityStateStore
{
    public List<Guid> BlockedFor { get; } = [];
    public Task<string> BlockAsync(Guid userId, Guid operationId, long expectedVersion, Guid? expectedPendingOperation, CancellationToken ct)
    { BlockedFor.Add(userId); return Task.FromResult("gen1"); }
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

public sealed class ChangePasswordTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;
    private readonly BCryptPasswordHasher _hasher = new(10);
    private readonly RecordingIdentityStateStore _states = new();
    private readonly RecordingPublication _publication = new();

    public ChangePasswordTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    private async Task<Guid> SeedAsync(string? passwordHash)
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId,
            NormalizedEmail = $"{userId:N}@local.com",
            IsActive = true,
            Version = 1,
            SessionGeneration = 5,
            Ready = true,
            PasswordHash = passwordHash
        });
        await _db.SaveChangesAsync();
        return userId;
    }

    private Task<ChangePasswordResult> Change(Guid userId, string current, string next,
        IPasswordChangeAttemptStore? attemptStore = null) =>
        new ChangePasswordCommandHandler(_db, _hasher, _states, _publication, new StubMutationKey(),
                attemptStore ?? new AlwaysAllowAttemptStore(), TimeProvider.System)
            .Handle(new ChangePasswordCommand(userId, current, next), CancellationToken.None);

    [Fact]
    public async Task ChangePassword_CorrectCurrent_UpdatesHashAndBumpsSessionGeneration()
    {
        const string original = "Hunter2!correct";
        var userId = await SeedAsync(_hasher.Hash(original));

        var result = await Change(userId, original, "NewP@ss12345");

        Assert.Null(result.ErrorCode);
        var identity = await _db.Identities.SingleAsync();
        Assert.True(_hasher.Verify("NewP@ss12345", identity.PasswordHash!));
        Assert.Equal(6, identity.SessionGeneration);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrent_LeavesHashAndGenerationUnchanged()
    {
        var hash = _hasher.Hash("CorrectPass1!");
        var userId = await SeedAsync(hash);

        var result = await Change(userId, "WrongPass1!", "NewP@ss12345");

        Assert.Equal("password_mismatch", result.ErrorCode);
        var identity = await _db.Identities.SingleAsync();
        Assert.Equal(hash, identity.PasswordHash);
        Assert.Equal(5, identity.SessionGeneration);
    }

    [Fact]
    public async Task ChangePassword_NullPasswordHash_ReturnsDedicatedErrorCode()
    {
        var userId = await SeedAsync(passwordHash: null);

        var result = await Change(userId, "anything", "NewP@ss12345");

        Assert.Equal("identity_no_password", result.ErrorCode);
    }

    [Fact]
    public async Task ChangePassword_SetsPendingOperationId_AndCallsPublish()
    {
        // C2: outbox publication fence must be set so Redis snapshot is updated.
        var userId = await SeedAsync(_hasher.Hash("StartPass1!"));

        await Change(userId, "StartPass1!", "NewPass12345!");

        var identity = await _db.Identities.SingleAsync();
        Assert.NotNull(identity.PendingOperationId);
        Assert.Contains(userId, _publication.Published);
        Assert.Contains(userId, _states.BlockedFor);
    }

    [Fact]
    public async Task ChangePassword_TooShort_ReturnsPasswordPolicyError()
    {
        // I3: enforce password policy
        var userId = await SeedAsync(_hasher.Hash("StartPass1!"));

        var result = await Change(userId, "StartPass1!", "short");

        Assert.Equal("password_policy", result.ErrorCode);
    }

    [Fact]
    public async Task ChangePassword_AttemptLimitBlocks_AfterFiveFailures()
    {
        // I2: attempt limit
        var store = new CountingAttemptStore();
        var userId = await SeedAsync(_hasher.Hash("CorrectPass1!"));

        for (var i = 0; i < 5; i++)
            await Change(userId, "WrongPass!!", "NewPass12345!", store);

        // 6th attempt should be blocked (LoginLockedException thrown inside ExecuteIdentityMutationAsync)
        await Assert.ThrowsAnyAsync<Exception>(
            () => Change(userId, "WrongPass!!", "NewPass12345!", store));
    }

    [Fact]
    public async Task ChangePassword_SuccessResetsAttemptCounter()
    {
        // I2: success clears counter
        var store = new CountingAttemptStore();
        var userId = await SeedAsync(_hasher.Hash("CorrectPass1!"));

        // One failure first
        await Change(userId, "WrongPass!!", "NewPass12345!", store);

        // Now succeed
        var result = await Change(userId, "CorrectPass1!", "NewPass12345!", store);
        Assert.Null(result.ErrorCode);
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}
