using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public class AiChatThread : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid NotebookId { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = "Đoạn chat mới";

    public AiChatNotebook Notebook { get; set; } = null!;
    public ICollection<AiChatMessage> Messages { get; set; } = new List<AiChatMessage>();
}
