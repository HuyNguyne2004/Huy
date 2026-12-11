using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public class AiChatNotebookFile : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid NotebookId { get; set; }
    public Guid FileId { get; set; }
    public Guid? ArchiveMemberId { get; set; }
    public Guid TargetMemberKey { get; set; }
    public string? MemberPathSnapshot { get; set; }

    public AiChatNotebook Notebook { get; set; } = null!;
}
