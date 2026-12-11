using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>Durable compensation journal. Completed is committed atomically with logical placement.</summary>
public sealed class StorageMoveOperation : BaseEntity
{
    public string Kind { get; set; } = "Move";
    public Guid TenantId { get; set; }
    public Guid ActorId { get; set; }
    public Guid ResourceId { get; set; }
    public bool IsFolder { get; set; }
    public Guid? DestinationId { get; set; }
    public string RequestKey { get; set; } = "";
    public string State { get; set; } = "Preparing";
    public string StepsJson { get; set; } = "[]";
    public string? ErrorCode { get; set; }
}
