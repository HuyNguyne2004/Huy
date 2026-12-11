using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace CleanArchCqrs.Infrastructure.StorageOperations;

// Cross-process writer fencing. Hold the lease around the WHOLE mutating request/worker unit,
// including its remote side effects, not merely SaveChanges (ExecuteUpdate bypasses SaveChanges).
public sealed class StorageOperationGate(IConfiguration configuration)
{
    private readonly SemaphoreSlim slots = new(Math.Clamp((int)new MySqlConnectionStringBuilder(
        configuration.GetConnectionString("DefaultConnection") ?? "").MaximumPoolSize / 4, 1, 16));
    public async Task<IAsyncDisposable?> EnterAsync(Guid? tenant, bool exclusive, CancellationToken ct,
        bool storageMove = false, bool moveRecovery = false)
    {
        await slots.WaitAsync(ct);
        var connection = new MySqlConnection(configuration.GetConnectionString("DefaultConnection"));
        try
        {
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SET SESSION innodb_lock_wait_timeout=5";
            await command.ExecuteNonQueryAsync(ct);
            var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            command.Transaction = transaction;
            // Normal writers share the fence; exclusive operations wait for all in-flight writers.
            command.CommandText = exclusive || storageMove || moveRecovery ? "SELECT Id FROM StorageOperationGate WHERE Id=1 FOR UPDATE"
                : "SELECT Id FROM StorageOperationGate WHERE Id=1 LOCK IN SHARE MODE";
            if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 1) throw new StorageOperationException("STORAGE_FENCE_MISSING");
            if (!moveRecovery)
            {
                command.CommandText = "SELECT EXISTS(SELECT 1 FROM StorageMoveOperations WHERE State NOT IN ('Completed','RolledBack'))";
                if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 0)
                    throw new StorageOperationException("STORAGE_MOVE_RECOVERY_REQUIRED");
            }
            return new Lease(connection, transaction, slots, ct);
        }
        catch (MySqlException e) when (e.Number == 1205) { await connection.DisposeAsync(); slots.Release(); throw new StorageOperationException("STORAGE_WRITER_BUSY"); }
        catch { await connection.DisposeAsync(); slots.Release(); throw; }
    }
    // Unit fixtures without this infrastructure service keep their existing behavior.
    public static async Task<IAsyncDisposable?> WorkerAsync(IServiceProvider services, CancellationToken ct)
        => services.GetService<StorageOperationGate>() is { } gate ? await gate.EnterAsync(null, false, ct) : new EmptyLease();
    private sealed class EmptyLease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    public static CancellationToken Cancellation(IAsyncDisposable? lease, CancellationToken fallback) => lease is Lease active ? active.Token : fallback;
    private sealed class Lease : IAsyncDisposable
    {
        private readonly MySqlConnection connection;
        private readonly MySqlTransaction transaction;
        private readonly SemaphoreSlim slots;
        private readonly CancellationTokenSource stop;
        private readonly Task heartbeat;
        private int disposed;
        public CancellationToken Token => stop.Token;
        public Lease(MySqlConnection connection, MySqlTransaction transaction, SemaphoreSlim slots, CancellationToken ct = default)
        {
            this.connection = connection; this.transaction = transaction; this.slots = slots;
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct); heartbeat = CheckAsync();
        }
        private async Task CheckAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(2000, stop.Token);
                    await using var query = connection.CreateCommand();
                    query.Transaction = transaction; query.CommandText = "SELECT 1";
                    if (Convert.ToInt32(await query.ExecuteScalarAsync(stop.Token)) != 1) { stop.Cancel(); return; }
                }
            }
            catch { stop.Cancel(); }
        }
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Cancel(); await heartbeat;
            try
            {
                await transaction.RollbackAsync();
            }
            finally { await connection.DisposeAsync(); stop.Dispose(); slots.Release(); }
        }
    }
}
