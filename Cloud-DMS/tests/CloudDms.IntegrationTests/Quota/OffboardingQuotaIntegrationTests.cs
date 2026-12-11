using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Services;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudDms.IntegrationTests.Quota;

[Collection("Multipart recovery quota MySQL")]
public sealed class OffboardingQuotaIntegrationTests(MySqlFixture mysql)
{
    private async Task<(User User, FileUploadSession Session)> SeedAsync()
    {
        await using var db = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "Offboard", Guid.NewGuid().ToString("N")[..8], 10000) { StorageUsedBytes = 1500 };
        var department = new Department(Guid.NewGuid(), tenant.Id, "Offboard", "OFF") { QuotaBytes = 5000, UsedBytes = 1500 };
        var provider = new StorageProvider { Name = "Offboard", TotalCapacityBytes = 10000, UsedCapacityBytes = 1500, StagingUsedBytes = 1000, IsActive = true };
        var user = new User(tenant.Id, department.Id, $"{Guid.NewGuid():N}@test.example", "Offboard", "User", null);
        var root = new QuotaAllocation { TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenant.Id,
            StorageProviderId = provider.Id, GrantedBytes = 10000, AllocatedToChildrenBytes = 5000, UsedBytes = 1500 };
        root.RootAllocationId = root.Id;
        var parent = new QuotaAllocation { TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.Department, OwnerId = department.Id,
            StorageProviderId = provider.Id, ParentAllocationId = root.Id, RootAllocationId = root.Id,
            GrantedBytes = 5000, AllocatedToChildrenBytes = 5000, UsedBytes = 1500 };
        var leaf = new QuotaAllocation { TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id, ParentAllocationId = parent.Id, RootAllocationId = root.Id, GrantedBytes = 5000, UsedBytes = 1500 };
        var session = new FileUploadSession { TenantId = tenant.Id, UserId = user.Id, QuotaUserId = user.Id,
            DepartmentId = department.Id, ProviderId = provider.Id, QuotaAllocationId = leaf.Id,
            ReservedBytes = 1000, QuotaReservedBytes = 1000, ProviderReservedBytes = 1000,
            IdempotencyKey = Guid.NewGuid().ToString("N"), RequestHash = new string('a', 64), ObjectKey = "test-object",
            MultipartUploadId = "test-upload", FileName = "test.zip", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        db.Tenants.Add(tenant); db.Departments.Add(department); db.StorageProviders.Add(provider); db.Users.Add(user);
        db.QuotaAllocations.AddRange(root, parent, leaf);
        db.UserStorageQuotas.Add(new UserStorageQuota { UserId = user.Id, DepartmentId = department.Id, QuotaBytes = 5000, UsedBytes = 1500 });
        db.FileUploadSessions.Add(session);
        db.QuotaReservations.Add(new QuotaReservation { TenantId = tenant.Id, DepartmentId = department.Id, UserId = user.Id,
            IdempotencyKey = Guid.NewGuid().ToString("N"), SizeBytes = 1000 });
        await db.SaveChangesAsync();
        return (user, session);
    }

    [Fact]
    public async Task ConcurrentCancellationRefundsTheWholeChainOnce()
    {
        var seed = await SeedAsync();
        await using var first = mysql.CreateDbContext();
        await using var second = mysql.CreateDbContext();
        var results = await Task.WhenAll(
            new UploadSessionCancellation(first, new UploadQuota(first)).CancelAsync(seed.Session, FileUploadStatus.Failed, default),
            new UploadSessionCancellation(second, new UploadQuota(second)).CancelAsync(seed.Session, FileUploadStatus.Failed, default));
        Assert.Single(results, x => x);
        await using var verify = mysql.CreateDbContext();
        Assert.All(await verify.QuotaAllocations.Where(a => a.TenantId == seed.Session.TenantId).ToArrayAsync(), a => Assert.Equal(500, a.UsedBytes));
        Assert.Equal(500, (await verify.Tenants.SingleAsync(t => t.Id == seed.Session.TenantId)).StorageUsedBytes);
        Assert.Equal(1500, (await verify.StorageProviders.SingleAsync(p => p.Id == seed.Session.ProviderId)).UsedCapacityBytes);
    }

    [Fact]
    public async Task RollbackRestoresReservationAndRefundMarker()
    {
        var seed = await SeedAsync();
        await using (var db = mysql.CreateDbContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            Assert.True(await new UploadSessionCancellation(db, new UploadQuota(db)).CancelAsync(seed.Session, FileUploadStatus.Failed, default));
            await tx.RollbackAsync();
        }
        await using var verify = mysql.CreateDbContext();
        var session = await verify.FileUploadSessions.SingleAsync(s => s.Id == seed.Session.Id);
        Assert.Null(session.QuotaReleasedAt); Assert.Equal(FileUploadStatus.Pending, session.Status);
        Assert.Equal(1500, (await verify.QuotaAllocations.SingleAsync(a => a.Id == session.QuotaAllocationId)).UsedBytes);
    }

    [Fact]
    public async Task RevocationPreservesLegacyReservationAmountAndClosesUploadFence()
    {
        var seed = await SeedAsync();
        await using (var db = mysql.CreateDbContext())
            await new DataHandoverEngine(db, NullLogger<DataHandoverEngine>.Instance).RevokeUserAccessAsync(seed.User.Id, autoSaveChanges: true);
        await using var verify = mysql.CreateDbContext();
        var reservation = await verify.QuotaReservations.SingleAsync(r => r.UserId == seed.User.Id);
        Assert.Equal(QuotaReservationState.Released, reservation.State); Assert.Equal(1000, reservation.SizeBytes);
        await using var tx = await verify.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<CleanArchCqrs.Application.Common.Exceptions.AuthorizationChangedException>(
            () => UploadLifecycleFence.AcquireAsync(verify, seed.User.Id, default));
    }
}
