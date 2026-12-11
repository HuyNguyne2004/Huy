using CloudDms.Auth.Infrastructure.Security;
using Xunit;

namespace AuthService.UnitTests.TwoFactor;

public sealed class TotpTests
{
    // Secret from RFC 6238: ASCII bytes of "12345678901234567890"
    private static readonly byte[] RfcSecret = "12345678901234567890"u8.ToArray();

    [Fact]
    public void Verify_SixDigitsThirtySecondSha1_MatchesKnownVector()
    {
        // RFC 6238 test vector: T=59s → step=1 (floor(59/30)=1), TOTP=287082
        var code = TotpVerifier.Compute(RfcSecret, 59 / 30);
        Assert.Equal("287082", code);
    }

    [Fact]
    public void Verify_CurrentWindowCode_Accepted()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(900)); // step=30
        var verifier = new TotpVerifier(clock);
        var code = TotpVerifier.Compute(RfcSecret, 30);
        Assert.True(verifier.Verify(RfcSecret, code, 0, out var used));
        Assert.Equal(30, used);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Verify_AdjacentWindowCode_Accepted(int stepOffset)
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(900)); // step=30
        var verifier = new TotpVerifier(clock);
        var code = TotpVerifier.Compute(RfcSecret, 30 + stepOffset);
        Assert.True(verifier.Verify(RfcSecret, code, 0, out _));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    public void Verify_WindowBeyondOneStep_Rejected(int stepOffset)
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(900)); // step=30
        var verifier = new TotpVerifier(clock);
        var code = TotpVerifier.Compute(RfcSecret, 30 + stepOffset);
        Assert.False(verifier.Verify(RfcSecret, code, 0, out _));
    }

    [Fact]
    public void Verify_ReplayOfLastUsedStep_Rejected()
    {
        // Code is valid for the step, but usedStep <= lastUsedStep → reject.
        var clock = new FakeClock(DateTimeOffset.UnixEpoch.AddSeconds(900)); // step=30
        var verifier = new TotpVerifier(clock);
        var code = TotpVerifier.Compute(RfcSecret, 30);
        // Pretend step 30 was already used.
        Assert.False(verifier.Verify(RfcSecret, code, 30, out _));
        // Also reject adjacent steps that have been consumed.
        var prev = TotpVerifier.Compute(RfcSecret, 29);
        Assert.False(verifier.Verify(RfcSecret, prev, 30, out _));
    }
}

/// <summary>Minimal TimeProvider stub for deterministic TOTP tests.</summary>
internal sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
