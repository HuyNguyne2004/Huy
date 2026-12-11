using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Infrastructure.Archives;

public sealed class ArchiveStagingLease(IServiceScopeFactory scopes) : IArchiveStagingLease
{
    public async Task<string> UploadAsync(Guid operationId, Guid leaseId, Func<CancellationToken, Task<string>> upload, CancellationToken ct)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pulse = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = HeartbeatAsync(operationId, leaseId, work, pulse.Token);
        try { return await upload(work.Token); }
        finally { await pulse.CancelAsync(); await heartbeat; }
    }
    private async Task HeartbeatAsync(Guid id, Guid lease, CancellationTokenSource work, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), ct);
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTimeOffset.UtcNow; var until = now.AddMinutes(2);
                var row = db.ArchiveUpdateOperations.Where(x => x.Id == id && x.Status == "Preparing" && x.LeaseId == lease
                    && x.LeasedUntil > now && x.ExpiresAt > now);
                if (db.Database.IsRelational())
                {
                    if (await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.LeasedUntil, until), ct) != 1) { work.Cancel(); return; }
                }
                else
                {
                    var item = await row.SingleOrDefaultAsync(ct);
                    if (item is null) { work.Cancel(); return; }
                    item.LeasedUntil = until; await db.SaveChangesAsync(ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { work.Cancel(); }
    }
}
