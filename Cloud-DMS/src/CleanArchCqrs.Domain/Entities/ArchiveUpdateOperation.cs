using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

// No credentials or security snapshots are persisted; the live session is revalidated.
public sealed class ArchiveUpdateOperation : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid ActorId { get; set; }
    public Guid SessionId { get; set; }
    public Guid FileId { get; set; }
    public long ExpectedVersion { get; set; }
    public Guid ProviderId { get; set; }
    public Guid AllocationId { get; set; }
    public Guid? FolderId { get; set; }
    public Guid DriveOwnerId { get; set; }
    public string KeyHash { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public string Conflict { get; set; } = "keepBoth";
    public string Status { get; set; } = "Preparing";
    public string? FailureCode { get; set; }
    public string ManifestJson { get; set; } = "[]";
    public string? ParentKey { get; set; }
    public string? AdditionKey { get; set; }
    public long AdditionSize { get; set; }
    public Guid OutputIntentId { get; set; } = Guid.NewGuid();
    public string? OutputKey { get; set; }
    public long ReservedBytes { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeasedUntil { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? CleanedAt { get; set; }
    public long? PublishedVersion { get; set; }
}
