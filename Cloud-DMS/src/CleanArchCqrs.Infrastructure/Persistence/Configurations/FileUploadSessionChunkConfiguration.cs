using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class FileUploadSessionChunkConfiguration : IEntityTypeConfiguration<FileUploadSessionChunk>
{
    public void Configure(EntityTypeBuilder<FileUploadSessionChunk> b)
    {
        b.ToTable("FileUploadSessionChunks");
        b.HasKey(c => new { c.SessionId, c.SequenceNumber });
        b.HasOne<FileUploadSession>().WithMany()
            .HasForeignKey(c => c.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
