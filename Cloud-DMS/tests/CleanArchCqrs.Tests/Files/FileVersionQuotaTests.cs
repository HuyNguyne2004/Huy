using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Unit tests for QuotaPlacementService.PickForVersionAsync (spec 5.6.1).
/// </summary>
public sealed class FileVersionQuotaTests
{
    private static (StorageProvider provider, Tenant tenant, Department dept, User user, QuotaAllocation alloc)
        SeedLeaf(Infrastructure.Persistence.AppDbContext ctx, long granted, long used)
    {
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Drive-" + Guid.NewGuid().ToString("N")[..4],
            Type = StorageProviderType.GoogleDrive, TotalCapacityBytes = 10_000_000_000L, IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "T", Code = "T" + Guid.NewGuid().ToString("N")[..4],
            StorageQuotaBytes = 10_000_000_000L
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT",
            Code = "IT" + Guid.NewGuid().ToString("N")[..3],
            QuotaBytes = 5_000_000_000L, IsActive = true
        };
        var user = new User(tenant.Id, dept.Id, $"u{Guid.NewGuid():N}@t.test", "A", "B", null);
        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id, RootAllocationId = allocId,
            GrantedBytes = granted, UsedBytes = used
        };
        ctx.StorageProviders.Add(provider);
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.Add(user);
        ctx.QuotaAllocations.Add(alloc);
        ctx.UserStorageQuotas.Add(new UserStorageQuota { UserId = user.Id, QuotaBytes = granted, UsedBytes = used });
        return (provider, tenant, dept, user, alloc);
    }

    private static DriveRef MakePersonalDrive(User user, Tenant tenant, Department dept) =>
        new(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

    private static FileChunk MakeChunk(Guid allocId, int seq, long offset, long size, Guid? providerId = null) =>
        new() { Id = Guid.NewGuid(), AllocationId = allocId, SequenceNumber = seq, Offset = offset, SizeBytes = size, StorageProviderId = providerId };

    // ── Test 1: larger version reserves only the delta ────────────────────────

    [Fact]
    public async Task NewVersion_Larger_OnlyDeltaReserved()
    {
        // v1 = 800 MB on leaf1; v2 = 1100 MB → delta = 300 MB
        const long mb = 1_048_576L;
        const long v1Size = 800 * mb;
        const long v2Size = 1100 * mb;
        const long delta = v2Size - v1Size;

        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, alloc) = SeedLeaf(ctx, granted: 2000 * mb, used: v1Size);
        await ctx.SaveChangesAsync();

        var drive = MakePersonalDrive(user, tenant, dept);
        var oldChunk = MakeChunk(alloc.Id, 0, 0, v1Size, provider.Id);

        var quota = new UploadQuota(ctx);
        var svc = new QuotaPlacementService(ctx, uploadQuota: quota);

        var plan = await svc.PickForVersionAsync(drive, v2Size, [oldChunk], CancellationToken.None);

        // Plan covers all of v2: inherited chunk + one delta chunk
        plan.Entries.Should().HaveCount(2);
        plan.Entries[0].AllocationId.Should().Be(alloc.Id);
        plan.Entries[0].SizeBytes.Should().Be(v1Size);
        plan.Entries[0].Offset.Should().Be(0);
        plan.Entries[1].SizeBytes.Should().Be(delta);
        plan.Entries[1].Offset.Should().Be(v1Size); // delta placed right after inherited
    }

    // ── Test 2: smaller version releases the delta ────────────────────────────

    [Fact]
    public async Task NewVersion_Smaller_DeltaReleased()
    {
        // v1 = 1300 MB across 2 chunks; v2 = 1000 MB → release 300 MB from last chunk
        const long mb = 1_048_576L;
        const long chunk0Size = 1000 * mb;
        const long chunk1Size = 300 * mb;
        const long v2Size = 1000 * mb;

        using var ctx = TestDbContextFactory.Create();
        var (provider1, tenant, dept, user, alloc1) = SeedLeaf(ctx, granted: 2000 * mb, used: chunk0Size);
        // Second leaf allocation
        var provider2 = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Drive2", Type = StorageProviderType.S3,
            TotalCapacityBytes = 10_000_000_000L, IsActive = true, ConfigEncrypted = string.Empty
        };
        var alloc2Id = Guid.NewGuid();
        var alloc2 = new QuotaAllocation
        {
            Id = alloc2Id, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider2.Id, RootAllocationId = alloc2Id,
            GrantedBytes = 2000 * mb, UsedBytes = chunk1Size
        };
        ctx.StorageProviders.Add(provider2);
        ctx.QuotaAllocations.Add(alloc2);
        await ctx.SaveChangesAsync();

        var drive = MakePersonalDrive(user, tenant, dept);
        var c0 = MakeChunk(alloc1.Id, 0, 0, chunk0Size, provider1.Id);
        var c1 = MakeChunk(alloc2.Id, 1, chunk0Size, chunk1Size, provider2.Id);

        var quota = new UploadQuota(ctx);
        var svc = new QuotaPlacementService(ctx, uploadQuota: quota);

        var plan = await svc.PickForVersionAsync(drive, v2Size, [c0, c1], CancellationToken.None);

        // Plan contains only the first chunk — chunk1 (last by SequenceNumber) was dropped
        plan.Entries.Should().HaveCount(1);
        plan.Entries[0].AllocationId.Should().Be(alloc1.Id);
        plan.Entries[0].SizeBytes.Should().Be(chunk0Size);
        plan.Entries[0].Offset.Should().Be(0);
    }

    // ── Test 3: same size returns plan unchanged, no quota DB changes ─────────

    [Fact]
    public async Task NewVersion_SameSize_NoDatabaseChange()
    {
        const long size = 500 * 1_048_576L;

        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, alloc) = SeedLeaf(ctx, granted: 2000 * 1_048_576L, used: size);
        await ctx.SaveChangesAsync();

        var drive = MakePersonalDrive(user, tenant, dept);
        var oldChunk = MakeChunk(alloc.Id, 0, 0, size, provider.Id);

        var svc = new QuotaPlacementService(ctx); // no uploadQuota — any call would throw

        var plan = await svc.PickForVersionAsync(drive, size, [oldChunk], CancellationToken.None);

        // Plan mirrors the single input chunk — no quota DB calls occurred
        plan.Entries.Should().HaveCount(1);
        plan.Entries[0].AllocationId.Should().Be(alloc.Id);
        plan.Entries[0].SizeBytes.Should().Be(size);
        plan.Entries[0].SequenceNumber.Should().Be(0);
    }
}
