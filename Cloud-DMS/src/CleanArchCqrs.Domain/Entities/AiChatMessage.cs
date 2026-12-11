using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public class AiChatMessage : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid ThreadId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string? CitationsJson { get; set; }
    public bool IsAborted { get; set; }

    public AiChatThread Thread { get; set; } = null!;
}
