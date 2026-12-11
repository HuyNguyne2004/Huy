using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.StorageOperations;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using Moq;
using System.Security.Cryptography;

namespace CloudDms.IntegrationTests.StorageOperations;

[CollectionDefinition("Storage operation MySQL", DisableParallelization = true)]
public sealed class StorageOperationMySqlCollection : ICollectionFixture<MySqlFixture> { }

[Collection("Storage operation MySQL")]
public sealed class StorageOperationGateIntegrationTests(MySqlFixture mysql)
{
    [Fact]
    public async Task PhysicalMoveExcludesOtherWritersAndRecoveryJournalFencesAfterCrash()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var gate = Gate();
        await using var moving = await gate.EnterAsync(Guid.NewGuid(), false, deadline.Token, storageMove: true);
        var writer = Gate().EnterAsync(Guid.NewGuid(), false, deadline.Token);
        await Task.Delay(150, deadline.Token); Assert.False(writer.IsCompleted);
        await using var db = mysql.CreateDbContext();
        var op = new StorageMoveOperation { TenantId = Guid.NewGuid(), ActorId = Guid.NewGuid(),
            ResourceId = Guid.NewGuid(), RequestKey = Guid.NewGuid().ToString(), State = "Moving" };
        db.StorageMoveOperations.Add(op); await db.SaveChangesAsync();
        try
        {
            await moving!.DisposeAsync();
            var failure = await Assert.ThrowsAsync<StorageOperationException>(() => writer);
            Assert.Equal("STORAGE_MOVE_RECOVERY_REQUIRED", failure.Message);
            await Assert.ThrowsAsync<StorageOperationException>(() => Gate().EnterAsync(null, true, deadline.Token));
            await using (var recovery = await Gate().EnterAsync(null, true, deadline.Token, moveRecovery: true))
                Assert.NotNull(recovery);
            op.State = "RolledBack"; await db.SaveChangesAsync();
            await using var next = await Gate().EnterAsync(op.TenantId, false, deadline.Token);
            Assert.NotNull(next);
        }
        finally { db.StorageMoveOperations.Remove(op); await db.SaveChangesAsync(); }
    }

    private StorageOperationGate Gate()
    {
        using var db = mysql.CreateDbContext();
        return new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:DefaultConnection"] = db.Database.GetConnectionString() }).Build());
    }
    [Fact]
    public async Task IndependentSharedWritersRunTogetherAndExclusiveOperationWaitsForBoth()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var firstGate = Gate(); var secondGate = Gate();
        await using var first = await firstGate.EnterAsync(Guid.NewGuid(), false, timeout.Token);
        await using var second = await secondGate.EnterAsync(Guid.NewGuid(), false, timeout.Token);
        Assert.NotNull(first); Assert.NotNull(second);
        var exclusive = secondGate.EnterAsync(null, true, timeout.Token);
        await Task.Delay(200, timeout.Token); Assert.False(exclusive.IsCompleted);
        await first!.DisposeAsync(); Assert.False(exclusive.IsCompleted);
        await second!.DisposeAsync(); await using var lease = await exclusive;
        Assert.NotNull(lease);
    }
}
