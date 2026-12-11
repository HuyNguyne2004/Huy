using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class FileChunk : BaseEntity
{
    public Guid FileContentVersionId { get; set; }
    public int SequenceNumber { get; set; }
    public long Offset { get; set; }
    public long SizeBytes { get; set; }
    public string ObjectKey { get; set; } = string.Empty;
    /// <summary>Null = chunk still in MinIO buffer, not yet on a Drive provider.</summary>
    public Guid? StorageProviderId { get; set; }
    public Guid AllocationId { get; set; }
    public ChunkStatus Status { get; set; } = ChunkStatus.Pending;
    public string? HashSha256 { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
