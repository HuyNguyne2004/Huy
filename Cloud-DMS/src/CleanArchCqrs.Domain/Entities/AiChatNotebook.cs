using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public class AiChatNotebook : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;

    public ICollection<AiChatNotebookFile> Sources { get; set; } = new List<AiChatNotebookFile>();
    public ICollection<AiChatThread> Threads { get; set; } = new List<AiChatThread>();
}
