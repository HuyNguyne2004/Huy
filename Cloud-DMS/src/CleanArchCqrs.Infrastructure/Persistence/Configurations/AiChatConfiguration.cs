using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class AiChatConfiguration :
    IEntityTypeConfiguration<AiChatNotebook>,
    IEntityTypeConfiguration<AiChatNotebookFile>,
    IEntityTypeConfiguration<AiChatThread>,
    IEntityTypeConfiguration<AiChatMessage>
{
    public void Configure(EntityTypeBuilder<AiChatNotebook> b)
    {
        b.ToTable("AiChatNotebooks");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.TenantId, x.Id });

        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.UserId, x.UpdatedAt });

        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<AiChatNotebookFile> b)
    {
        b.ToTable("AiChatNotebookFiles");
        b.HasKey(x => x.Id);

        b.Property(x => x.TargetMemberKey).IsRequired();
        b.Property(x => x.MemberPathSnapshot).HasMaxLength(512);

        b.HasIndex(x => new { x.TenantId, x.NotebookId, x.FileId, x.TargetMemberKey }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.FileId });

        b.HasOne(x => x.Notebook)
            .WithMany(n => n.Sources)
            .HasForeignKey(x => new { x.TenantId, x.NotebookId })
            .HasPrincipalKey(n => new { n.TenantId, n.Id })
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne<FileEntry>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.FileId })
            .HasPrincipalKey(f => new { f.TenantId, f.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<AiChatThread> b)
    {
        b.ToTable("AiChatThreads");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.TenantId, x.Id });

        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.UserId, x.NotebookId, x.UpdatedAt });

        b.HasOne(x => x.Notebook)
            .WithMany(n => n.Threads)
            .HasForeignKey(x => new { x.TenantId, x.NotebookId })
            .HasPrincipalKey(n => new { n.TenantId, n.Id })
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<AiChatMessage> b)
    {
        b.ToTable("AiChatMessages");
        b.HasKey(x => x.Id);

        b.Property(x => x.Role).HasMaxLength(32).IsRequired();
        b.Property(x => x.Content).HasColumnType("longtext").IsRequired();
        b.Property(x => x.CitationsJson).HasColumnType("longtext");
        b.Property(x => x.IsAborted).HasDefaultValue(false);

        b.HasIndex(x => new { x.TenantId, x.ThreadId, x.CreatedAt });

        b.HasOne(x => x.Thread)
            .WithMany(t => t.Messages)
            .HasForeignKey(x => new { x.TenantId, x.ThreadId })
            .HasPrincipalKey(t => new { t.TenantId, t.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
