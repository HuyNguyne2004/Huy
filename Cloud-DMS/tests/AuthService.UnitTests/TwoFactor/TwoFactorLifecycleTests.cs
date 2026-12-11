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

// Always-allow fake shared within this file.
internal sealed class AlwaysAllowAttempts : ITotpAttemptStore
{
    public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
    public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
}

// Locking fake: denies after first call to GetAsync when armed.
internal sealed class LockedAttempts : ITotpAttemptStore
{
    public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult(new TotpAttemptState(false, 5, DateTimeOffset.UtcNow.AddMinutes(15)));
    public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct) => GetAsync(userId, ct);
}

public sealed class TwoFactorLifecycleTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;
    private readonly TwoFactorSecretProtector _protector;
    private readonly FakeClock _clock = new(DateTimeOffset.UnixEpoch.AddSeconds(900)); // step=30
    private TotpVerifier Verifier => new(_clock);
    private static readonly AlwaysAllowAttempts AllowAll = new();

    public TwoFactorLifecycleTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _protector = new TwoFactorSecretProtector(Options.Create(new TwoFactorOptions
        {
            EncryptionKeyBase64 = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        }));
    }

    private async Task<Guid> SeedIdentityAsync()
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId, NormalizedEmail = $"{userId:N}@local.com",
            IsActive = true, Version = 1, Ready = true
        });
        await _db.SaveChangesAsync();
        return userId;
    }

    [Fact]
    public async Task Enroll_CreatesUnconfirmedRecord_AndDoesNotBlockLogin()
    {
        var userId = await SeedIdentityAsync();
        var result = await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        Assert.False(record.IsConfirmed);
        Assert.NotEmpty(result.SecretBase32);
        Assert.Contains("otpauth://totp/", result.OtpAuthUri);
        // SessionGeneration must not be touched.
        var identity = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.Equal(0, identity.SessionGeneration);
    }

    [Fact]
    public async Task Enroll_AlreadyConfirmed_Returns409()
    {
        // C3: re-enroll must not silently overwrite confirmed 2FA
        var userId = await SeedIdentityAsync();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);
        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var code = TotpVerifier.Compute(secret, 30);
        await new ConfirmCommandHandler(_db, _protector, Verifier, AllowAll).Handle(new ConfirmCommand(userId, code), default);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default));
        Assert.Contains("two_factor_already_enabled", ex.Message);
    }

    [Fact]
    public async Task Confirm_ValidCode_SetsIsConfirmedTrue()
    {
        var userId = await SeedIdentityAsync();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var code = TotpVerifier.Compute(secret, 30);

        var result = await new ConfirmCommandHandler(_db, _protector, Verifier, AllowAll).Handle(new ConfirmCommand(userId, code), default);

        Assert.True(result.Success);
        var updated = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        Assert.True(updated.IsConfirmed);
        Assert.NotNull(updated.ConfirmedAt);
    }

    [Fact]
    public async Task Confirm_InvalidCode_LeavesRecordUnconfirmed()
    {
        var userId = await SeedIdentityAsync();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        var result = await new ConfirmCommandHandler(_db, _protector, Verifier, AllowAll).Handle(new ConfirmCommand(userId, "000000"), default);

        Assert.False(result.Success);
        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        Assert.False(record.IsConfirmed);
    }

    [Fact]
    public async Task Confirm_Locked_ReturnsLockedError()
    {
        // I4: attempt limit on confirm
        var userId = await SeedIdentityAsync();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        var result = await new ConfirmCommandHandler(_db, _protector, Verifier, new LockedAttempts()).Handle(new ConfirmCommand(userId, "000000"), default);

        Assert.False(result.Success);
        Assert.Equal("locked", result.ErrorCode);
    }

    [Fact]
    public async Task Disable_ValidCode_RemovesRecord()
    {
        var userId = await SeedIdentityAsync();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        // Confirm first.
        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var code1 = TotpVerifier.Compute(secret, 30);
        await new ConfirmCommandHandler(_db, _protector, Verifier, AllowAll).Handle(new ConfirmCommand(userId, code1), default);

        // Use different step for disable (step 31 = 930s).
        var clock2 = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(930));
        var code2 = TotpVerifier.Compute(secret, 31);
        var result = await new DisableCommandHandler(_db, _protector, new TotpVerifier(clock2), AllowAll).Handle(new DisableCommand(userId, code2), default);

        Assert.True(result.Success);
        Assert.False(await _db.TwoFactors.AnyAsync(x => x.UserId == userId));
    }

    [Fact]
    public async Task Disable_Locked_ReturnsLockedError()
    {
        // I4: attempt limit on disable
        var userId = await SeedIdentityAsync();
        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);
        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var code = TotpVerifier.Compute(secret, 30);
        await new ConfirmCommandHandler(_db, _protector, Verifier, AllowAll).Handle(new ConfirmCommand(userId, code), default);

        var clock2 = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(930));
        var result = await new DisableCommandHandler(_db, _protector, new TotpVerifier(clock2), new LockedAttempts()).Handle(new DisableCommand(userId, "000000"), default);

        Assert.False(result.Success);
        Assert.Equal("locked", result.ErrorCode);
    }

    [Fact]
    public async Task SecretIsNeverStoredInPlaintext()
    {
        var userId = await SeedIdentityAsync();
        var enrollResult = await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var rawSecret = Base32.Decode(enrollResult.SecretBase32);
        // The stored bytes must not equal the plaintext secret.
        Assert.NotEqual(rawSecret, record.SecretEncrypted);
    }

    [Fact]
    public async Task SelfEnrollAndSelfDisable_DoNotBumpSessionGeneration()
    {
        var userId = await SeedIdentityAsync();
        var identityBefore = await _db.Identities.SingleAsync(x => x.UserId == userId);
        var genBefore = identityBefore.SessionGeneration;

        await new EnrollCommandHandler(_db, _protector).Handle(new EnrollCommand(userId), default);

        var record = await _db.TwoFactors.SingleAsync(x => x.UserId == userId);
        var secret = _protector.Unprotect(record.SecretEncrypted);
        var code1 = TotpVerifier.Compute(secret, 30);
        await new ConfirmCommandHandler(_db, _protector, Verifier, AllowAll).Handle(new ConfirmCommand(userId, code1), default);

        var clock2 = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(930));
        var code2 = TotpVerifier.Compute(secret, 31);
        await new DisableCommandHandler(_db, _protector, new TotpVerifier(clock2), AllowAll).Handle(new DisableCommand(userId, code2), default);

        var identityAfter = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.Equal(genBefore, identityAfter.SessionGeneration);
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}
