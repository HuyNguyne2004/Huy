using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class StorageMoveOperationConfiguration : IEntityTypeConfiguration<StorageMoveOperation>
{
    public void Configure(EntityTypeBuilder<StorageMoveOperation> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasMaxLength(32).HasDefaultValue("Move");
        b.Property(x => x.RequestKey).HasMaxLength(128);
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.ErrorCode).HasMaxLength(128);
        b.Property(x => x.StepsJson).HasColumnType("longtext");
        b.HasIndex(x => new { x.TenantId, x.ActorId, x.RequestKey }).IsUnique();
        b.HasIndex(x => x.State);
    }
}
