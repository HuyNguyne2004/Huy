using System.Security.Cryptography;
using CloudDms.Auth.Application.Common.Interfaces;
using Microsoft.Extensions.Options;

namespace CloudDms.Auth.Infrastructure.Security;

public sealed class TwoFactorOptions
{
    public string EncryptionKeyBase64 { get; set; } = string.Empty;
}

/// <summary>AES-256-GCM envelope: [12-byte nonce][ciphertext][16-byte tag].</summary>
public sealed class TwoFactorSecretProtector : ITwoFactorSecretProtector
{
    private readonly byte[] _key;

    public TwoFactorSecretProtector(IOptions<TwoFactorOptions> options)
    {
        var raw = options.Value.EncryptionKeyBase64;
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException("TwoFactor:EncryptionKeyBase64 is required.");
        _key = Convert.FromBase64String(raw);
        if (_key.Length != 32) throw new ArgumentException("TwoFactor:EncryptionKeyBase64 must be a 256-bit (32-byte) key.");
    }

    public byte[] Protect(byte[] secret)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[secret.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, secret, ciphertext, tag);
        return [.. nonce, .. ciphertext, .. tag];
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        const int nonceLen = 12, tagLen = 16;
        if (ciphertext.Length <= nonceLen + tagLen)
            throw new CryptographicException("Ciphertext too short.");
        var nonce = ciphertext[..nonceLen];
        var tag = ciphertext[^tagLen..];
        var data = ciphertext[nonceLen..^tagLen];
        var plaintext = new byte[data.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, data, tag, plaintext);
        return plaintext;
    }
}
