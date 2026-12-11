using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class OffboardingOperationConfiguration : IEntityTypeConfiguration<EmployeeOffboardingOperation>
{
    public void Configure(EntityTypeBuilder<EmployeeOffboardingOperation> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.KeyHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.PayloadHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.ResultJson).HasColumnType("json").IsRequired();
        b.HasIndex(x => new { x.TenantId, x.ActorUserId, x.KeyHash }).IsUnique();
        b.HasIndex(x => x.EmployeeId);
    }
}

public sealed class EmailDeliveryConfiguration : IEntityTypeConfiguration<EmailDelivery>
{
    public void Configure(EntityTypeBuilder<EmailDelivery> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Title).HasMaxLength(500).IsRequired();
        b.Property(x => x.Content).HasColumnType("longtext").IsRequired();
        b.Property(x => x.LastFailureCode).HasMaxLength(100);
        b.HasIndex(x => new { x.SentAt, x.NextAttemptAt, x.LeasedUntil });
    }
}
