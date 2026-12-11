namespace CloudDms.Auth.Domain.Entities;

public sealed class AuthTwoFactor
{
    public Guid UserId { get; set; }
    public byte[] SecretEncrypted { get; set; } = [];
    public bool IsConfirmed { get; set; }
    public long LastUsedStep { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ConfirmedAt { get; set; }
}
