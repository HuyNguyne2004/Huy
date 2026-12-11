using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public sealed class EmployeeOffboardingOperation : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid EmployeeId { get; set; }
    public long EmployeeAuthorizationVersion { get; set; }
    public string KeyHash { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public DateTimeOffset? SecurityEnqueuedAt { get; set; }
}
