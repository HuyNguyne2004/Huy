using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Xoá thông báo đã đọc cũ hơn <see cref="RetentionDays"/> ngày.
/// Chạy mỗi 24 giờ, xử lý tối đa 500 bản ghi mỗi lần.
/// </summary>
public sealed class NotificationCleanupWorker(
    IServiceScopeFactory scopes,
    ILogger<NotificationCleanupWorker> logger)
    : BackgroundService
{
    public const int RetentionDays = 30;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try { await ProcessAsync(DateTime.UtcNow, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Notification cleanup failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> ProcessAsync(DateTime nowUtc, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var cutoff = nowUtc.AddDays(-RetentionDays);

        var old = await db.Notifications
            .Where(n => n.IsRead && n.ReadAt <= cutoff)
            .OrderBy(n => n.ReadAt)
            .Take(500)
            .ToListAsync(ct);

        if (old.Count == 0) return 0;

        db.Notifications.RemoveRange(old);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Notification cleanup removed {Count} read notifications older than {Days} days.",
            old.Count, RetentionDays);

        return old.Count;
    }
}
