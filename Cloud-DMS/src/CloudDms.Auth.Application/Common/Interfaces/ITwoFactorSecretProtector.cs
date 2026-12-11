namespace CloudDms.Auth.Application.Common.Interfaces;

public interface ITwoFactorSecretProtector
{
    byte[] Protect(byte[] secret);
    byte[] Unprotect(byte[] ciphertext);
}
