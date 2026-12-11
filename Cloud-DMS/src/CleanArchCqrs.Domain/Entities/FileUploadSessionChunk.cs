namespace CleanArchCqrs.Domain.Entities;

public class FileUploadSessionChunk
{
    public Guid SessionId { get; set; }
    public int SequenceNumber { get; set; }
    public Guid AllocationId { get; set; }
    public Guid? StorageProviderId { get; set; }
    public long PlannedOffset { get; set; }
    public long PlannedSizeBytes { get; set; }
}
