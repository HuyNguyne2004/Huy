using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

// Durable delivery intent only. Invitation tokens are issued by Auth at delivery time.
public sealed class EmailDelivery : BaseEntity
{
    public Guid? TenantId { get; set; }
    public Guid RecipientUserId { get; set; }
    public bool IsEmployeeActivation { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeasedUntil { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? LastFailureCode { get; set; }
}
