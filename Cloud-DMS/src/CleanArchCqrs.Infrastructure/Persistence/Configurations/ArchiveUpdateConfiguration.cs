using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class ArchiveUpdateConfiguration : IEntityTypeConfiguration<ArchiveUpdateOperation>
{
    public void Configure(EntityTypeBuilder<ArchiveUpdateOperation> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.KeyHash).HasMaxLength(64);
        b.Property(x => x.PayloadHash).HasMaxLength(64);
        b.Property(x => x.TargetPath).HasMaxLength(512);
        b.Property(x => x.Conflict).HasMaxLength(16);
        b.Property(x => x.Status).HasMaxLength(16);
        b.Property(x => x.FailureCode).HasMaxLength(64);
        b.Property(x => x.ManifestJson).HasColumnType("longtext");
        b.Property(x => x.ParentKey).HasMaxLength(1024);
        b.Property(x => x.AdditionKey).HasMaxLength(1024);
        b.Property(x => x.OutputKey).HasMaxLength(1024);
        b.HasIndex(x => new { x.TenantId, x.ActorId, x.KeyHash }).IsUnique();
        b.HasIndex(x => new { x.Status, x.LeasedUntil, x.CleanedAt });
    }
}
