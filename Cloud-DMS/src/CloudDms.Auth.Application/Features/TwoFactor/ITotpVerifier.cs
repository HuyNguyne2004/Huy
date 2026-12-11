namespace CloudDms.Auth.Application.Features.TwoFactor;

public interface ITotpVerifier
{
    /// <summary>Verify a TOTP code. Returns true and sets usedStep if the code is valid and not replayed.</summary>
    bool Verify(byte[] secret, string code, long lastUsedStep, out long usedStep);
}
