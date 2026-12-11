using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class FileChunkConfiguration : IEntityTypeConfiguration<FileChunk>
{
    public void Configure(EntityTypeBuilder<FileChunk> b)
    {
        b.ToTable("FileChunks");
        b.HasKey(c => c.Id);
        b.Property(c => c.ObjectKey).HasMaxLength(1024).IsRequired();
        b.Property(c => c.HashSha256).HasMaxLength(64);
        // No FK to StorageProviders: provider can be deleted while chunks exist
        // No FK to QuotaAllocations: allocation may be archived
        b.HasIndex(c => new { c.FileContentVersionId, c.SequenceNumber });
    }
}
