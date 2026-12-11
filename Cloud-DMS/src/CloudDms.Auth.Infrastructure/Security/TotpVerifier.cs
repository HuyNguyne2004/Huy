using System.Security.Cryptography;
using CloudDms.Auth.Application.Features.TwoFactor;

namespace CloudDms.Auth.Infrastructure.Security;

/// <summary>TOTP: 6 digits, 30-second period, SHA1, ±1 step window.</summary>
public sealed class TotpVerifier(TimeProvider timeProvider) : ITotpVerifier
{
    public bool Verify(byte[] secret, string code, long lastUsedStep, out long usedStep)
    {
        usedStep = 0;
        if (code is not { Length: 6 } || !long.TryParse(code, out _)) return false;

        var currentStep = timeProvider.GetUtcNow().ToUnixTimeSeconds() / 30;

        for (var offset = -1; offset <= 1; offset++)
        {
            var step = currentStep + offset;
            if (step <= lastUsedStep) continue; // replay protection
            if (Compute(secret, step) == code)
            {
                usedStep = step;
                return true;
            }
        }
        return false;
    }

    public static string Compute(byte[] secret, long step)
    {
        var msg = new byte[8];
        for (var i = 7; i >= 0; i--)
        {
            msg[i] = (byte)(step & 0xFF);
            step >>= 8;
        }
        var hmac = HMACSHA1.HashData(secret, msg);
        var offset = hmac[^1] & 0x0F;
        var code = ((hmac[offset] & 0x7F) << 24
                  | (hmac[offset + 1] & 0xFF) << 16
                  | (hmac[offset + 2] & 0xFF) << 8
                  | (hmac[offset + 3] & 0xFF)) % 1_000_000;
        return code.ToString("D6");
    }
}
