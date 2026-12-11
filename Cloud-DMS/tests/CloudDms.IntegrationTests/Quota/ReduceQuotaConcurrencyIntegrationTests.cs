using System.Data;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("Reduce quota concurrency MySQL", DisableParallelization = true)]
public sealed class ReduceQuotaConcurrencyMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// Kiểm tra race condition giữa SetTotalAsync (Serializable) và ReserveAllocationAsync (upload).
/// Sau khi cả hai kết thúc: Granted >= Used trên mọi phần, và đúng một bên thất bại.
/// </summary>
[Collection("Reduce quota concurrency MySQL")]
public sealed class ReduceQuotaConcurrencyIntegrationTests(MySqlFixture mysql)
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed record Seeded(Guid LeafAllocationId, Guid UserId, Guid DeptId, Guid TenantId);

    private async Task<Seeded> SeedAsync()
    {
        await using var db = mysql.CreateDbContext();

        var tenantId   = Guid.NewGuid();
        var deptId     = Guid.NewGuid();
        var userId     = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "G-" + Guid.NewGuid().ToString("N")[..6],
            TotalCapacityBytes = 20 * GB, IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "RaceReduce", "RR" + Guid.NewGuid().ToString("N")[..8], 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT" + Guid.NewGuid().ToString("N")[..4]));
        db.Users.Add(new User(tenantId, deptId, $"u-{Guid.NewGuid():N}@test.example", "U", "U", null) { Id = userId });
        await db.SaveChangesAsync();

        var svc = new QuotaAllocationService(db);
        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 2 * GB, providerId, default);
        await db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.Department, deptId, 2 * GB, null, default);
        await db.SaveChangesAsync();
        await svc.GrantAsync(QuotaOwnerKind.User, userId, GB, null, default);
        await db.SaveChangesAsync();

        var leafId = (await db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == userId)).Id;

        return new(leafId, userId, deptId, tenantId);
    }

    [Fact]
    public async Task ConcurrentReduceAndUpload_NeverLeavesGrantedBelowUsed()
    {
        var seed = await SeedAsync();

        Exception? reduceEx = null;
        Exception? uploadEx = null;

        // (a) SetTotalAsync(User, 512 MiB) in Serializable transaction
        var reduceTask = Task.Run(async () =>
        {
            try
            {
                await using var db = mysql.CreateDbContext();
                var strategy = db.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async () =>
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                    var svc = new QuotaAllocationService(db);
                    await svc.SetTotalAsync(QuotaOwnerKind.User, seed.UserId, GB / 2, default);
                    await db.SaveChangesAsync();
                    await tx.CommitAsync();
                });
            }
            catch (Exception ex) { reduceEx = ex; }
        });

        // (b) ReserveAllocationAsync(leafId, 768 MiB) — upload that exceeds the remaining free space
        var uploadTask = Task.Run(async () =>
        {
            try
            {
                await using var db = mysql.CreateDbContext();
                var upload = new UploadQuota(db);
                await upload.ReserveAllocationAsync(seed.LeafAllocationId, 768 * 1024 * 1024, default);
                await db.SaveChangesAsync();
            }
            catch (Exception ex) { uploadEx = ex; }
        });

        await Task.WhenAll(reduceTask, uploadTask);

        // Post-condition: Granted >= Used on the leaf
        await using var check = mysql.CreateDbContext();
        var leaf = await check.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == seed.UserId);
        Assert.True(leaf.GrantedBytes >= leaf.UsedBytes,
            $"Invariant violated: Granted={leaf.GrantedBytes} < Used={leaf.UsedBytes}");

        // Exactly one side must fail (XOR): both-succeed means no serialization; both-fail means spurious rejection.
        Assert.True((reduceEx is null) ^ (uploadEx is null),
            $"Exactly one side must fail. reduce: {reduceEx?.Message ?? "ok"}, upload: {uploadEx?.Message ?? "ok"}");
    }
}
