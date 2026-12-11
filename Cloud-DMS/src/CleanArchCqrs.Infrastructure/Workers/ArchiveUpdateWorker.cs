using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

// Polls only known update operations, never healthy Drive folders or files.
public sealed class ArchiveUpdateWorker(IServiceScopeFactory scopes, ILogger<ArchiveUpdateWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("Archive update poll failed ({Code}).", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<ArchiveUpdateService>();
        var now = DateTimeOffset.UtcNow;
        var stagingCutoff = DateTime.UtcNow.AddMinutes(-2);
        var preparing = await db.ArchiveUpdateOperations.Where(x => x.Status == "Preparing" && x.CreatedAt < stagingCutoff
            && x.ExpiresAt > now).OrderBy(x => x.CreatedAt).Select(x => x.Id).Take(5).ToArrayAsync(ct);
        foreach (var id in preparing)
        {
            using var recovery = scopes.CreateScope();
            await recovery.ServiceProvider.GetRequiredService<ArchiveUpdateService>().RecoverPreparingAsync(id, ct);
        }
        // A request killed during staging is terminal after its deadline; intent cleanup finds lost acknowledgements.
        var expired = await db.ArchiveUpdateOperations.Where(x => x.ExpiresAt <= now
            && (x.Status == "Preparing" || x.Status == "Queued" || x.Status == "Running")
            && (x.LeasedUntil == null || x.LeasedUntil <= now)).ToArrayAsync(ct);
        foreach (var job in expired) { job.Status = "Failed"; job.FailureCode = "EXPIRED"; }
        await db.SaveChangesAsync(ct);
        var terminal = await db.ArchiveUpdateOperations.Where(x => x.CleanedAt == null
            && (x.Status == "Completed" || x.Status == "Failed" || x.Status == "Cancelled")
            && (x.LeasedUntil == null || x.LeasedUntil <= now)).OrderBy(x => x.CreatedAt).Select(x => x.Id).Take(5).ToArrayAsync(ct);
        foreach (var id in terminal)
        {
            using var cleanup = scopes.CreateScope();
            try { await cleanup.ServiceProvider.GetRequiredService<ArchiveUpdateService>().CleanupAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Archive cleanup deferred for {OperationId} ({Code}).", id, ex.GetType().Name);
                using var deferred = scopes.CreateScope();
                var cleanupDb = deferred.ServiceProvider.GetRequiredService<AppDbContext>();
                var job = await cleanupDb.ArchiveUpdateOperations.SingleAsync(x => x.Id == id, ct);
                job.LeasedUntil = DateTimeOffset.UtcNow.AddMinutes(1); await cleanupDb.SaveChangesAsync(ct);
            }
        }
        db.ChangeTracker.Clear();
        var candidate = await db.ArchiveUpdateOperations.Where(x => (x.Status == "Queued" || x.Status == "Running")
            && x.ExpiresAt > now && (x.LeasedUntil == null || x.LeasedUntil <= now)).OrderBy(x => x.CreatedAt)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        if (candidate is not Guid jobId) return;
        var lease = Guid.NewGuid(); var until = now.AddMinutes(2);
        var row = db.ArchiveUpdateOperations.Where(x => x.Id == jobId && (x.Status == "Queued" || x.Status == "Running")
            && (x.LeasedUntil == null || x.LeasedUntil <= now));
        if (db.Database.IsRelational())
        {
            if (await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Running").SetProperty(x => x.LeaseId, lease)
                .SetProperty(x => x.LeasedUntil, until), ct) != 1) return;
        }
        else
        {
            var job = await row.SingleOrDefaultAsync(ct); if (job is null) return;
            job.Status = "Running"; job.LeaseId = lease; job.LeasedUntil = until; await db.SaveChangesAsync(ct);
        }
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pulse = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = HeartbeatAsync(jobId, lease, work, pulse.Token);
        try
        {
            using var processing = scopes.CreateScope();
            await processing.ServiceProvider.GetRequiredService<ArchiveUpdateService>().ProcessAsync(jobId, lease, work.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* Leave lease for crash recovery. */ }
        catch (Exception ex)
        {
            using var failure = scopes.CreateScope();
            var failureDb = failure.ServiceProvider.GetRequiredService<AppDbContext>();
            var code = ex switch { ArchiveUpdateConflictException => "VERSION_CONFLICT",
                    ArchiveUpdateScanException => "SCAN_FAILED", UploadQuotaExceededException => "QUOTA_EXCEEDED",
                    AuthorizationChangedException => "ACCESS_CHANGED", SecurityUnavailableException => "SECURITY_UNAVAILABLE",
                    ArgumentException => "INVALID_PACKAGE", _ => "UPDATE_FAILED" };
            var failed = failureDb.ArchiveUpdateOperations.Where(x => x.Id == jobId && x.Status == "Running" && x.LeaseId == lease);
            if (failureDb.Database.IsRelational())
                await failed.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Failed").SetProperty(x => x.FailureCode, code), ct);
            else
            {
                var job = await failed.SingleOrDefaultAsync(ct);
                if (job is not null) { job.Status = "Failed"; job.FailureCode = code; await failureDb.SaveChangesAsync(ct); }
            }
            logger.LogWarning("Archive update {OperationId} failed ({Code}).", jobId, ex.GetType().Name);
        }
        finally
        {
            await pulse.CancelAsync();
            try { await heartbeat; } catch (OperationCanceledException) { }
            // A terminal operation is cleaned only after any prior remote request's lease has expired.
        }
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
                var until = DateTimeOffset.UtcNow.AddMinutes(2);
                var query = db.ArchiveUpdateOperations.Where(x => x.Id == id && x.LeaseId == lease && x.Status == "Running"
                    && x.LeasedUntil > DateTimeOffset.UtcNow && x.ExpiresAt > DateTimeOffset.UtcNow);
                if (db.Database.IsRelational())
                {
                    if (await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.LeasedUntil, until), ct) != 1) { work.Cancel(); return; }
                }
                else
                {
                    var job = await query.SingleOrDefaultAsync(ct);
                    if (job is null) { work.Cancel(); return; }
                    job.LeasedUntil = until; await db.SaveChangesAsync(ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { work.Cancel(); }
    }
}
