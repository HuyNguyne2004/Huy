using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.StorageOperations;
using CleanArchCqrs.Infrastructure.StorageMoves;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

public sealed class StorageMoveRecoveryWorker(IServiceScopeFactory scopes, StorageOperationGate gate,
    ILogger<StorageMoveRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Avoid taking the exclusive writer fence when no recovery work exists.
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var id = await db.StorageMoveOperations.IgnoreQueryFilters().Where(o => o.State != "Completed" && o.State != "RolledBack")
                    .OrderBy(o => o.UpdatedAt ?? o.CreatedAt).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(stoppingToken);
                if (id.HasValue)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    deadline.CancelAfter(TimeSpan.FromMinutes(5));
                    await using var lease = await gate.EnterAsync(null, true, deadline.Token, moveRecovery: true);
                    if (lease is not null)
                    {
                        var kind = await db.StorageMoveOperations.IgnoreQueryFilters().Where(o => o.Id == id.Value).Select(o => o.Kind).SingleAsync(deadline.Token);
                        if (kind == "ProvisionFolder")
                            await scope.ServiceProvider.GetRequiredService<FolderStorageLifecycle>().RecoverAsync(id.Value, StorageOperationGate.Cancellation(lease, deadline.Token));
                        else if (kind == "AlignPlacement")
                            await scope.ServiceProvider.GetRequiredService<StoragePlacementRecovery>().RecoverAsync(id.Value, StorageOperationGate.Cancellation(lease, deadline.Token));
                        else await scope.ServiceProvider.GetRequiredService<PhysicalFirstMoveService>()
                            .RecoverAsync(id.Value, StorageOperationGate.Cancellation(lease, deadline.Token));
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { logger.LogWarning("Storage move recovery deferred; operation journal and writer fence retained."); }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
