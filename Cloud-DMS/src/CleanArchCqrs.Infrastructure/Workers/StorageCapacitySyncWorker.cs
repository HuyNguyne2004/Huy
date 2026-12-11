using System.Collections.Concurrent;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Background worker đọc lại dung lượng thật từ nhà cung cấp định kỳ (mỗi 1 giờ)
/// và gọi <see cref="IStorageProviderAlertMonitor.ReevaluateAsync"/> sau khi cập nhật.
/// </summary>
public sealed class StorageCapacitySyncWorker(IServiceScopeFactory scopes, ILogger<StorageCapacitySyncWorker> logger)
    : BackgroundService
{
    // R16: đếm số lần liên tiếp gặp lỗi reauth-required mỗi provider; reset khi có lần thành công.
    private readonly ConcurrentDictionary<Guid, int> _consecutiveReauthFailures = new();
    // Chống dội cảnh báo lỗi cấu hình ứng dụng: tối đa 1 lần/24h mỗi provider.
    private readonly ConcurrentDictionary<Guid, DateTime> _lastAppConfigAlertAt = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try { await ProcessAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "StorageCapacitySync processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Public for unit-test access. Returns the count of providers successfully updated.
    /// </summary>
    public async Task<int> ProcessAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var storageLease = await CleanArchCqrs.Infrastructure.StorageOperations.StorageOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (storageLease is null) return 0;
        ct = CleanArchCqrs.Infrastructure.StorageOperations.StorageOperationGate.Cancellation(storageLease, ct);
        var storageServiceFactory = scope.ServiceProvider.GetRequiredService<IStorageServiceFactory>();
        var alertMonitor = scope.ServiceProvider.GetRequiredService<IStorageProviderAlertMonitor>();

        var providers = await db.StorageProviders
            .Where(p => p.IsActive)
            .ToListAsync(ct);

        int updated = 0;

        foreach (var provider in providers)
        {
            try
            {
                var service = storageServiceFactory.CreateService(provider);
                var quota = await service.GetProviderQuotaAsync(ct);

                provider.TotalCapacityBytes = quota.TotalCapacityBytes;
                provider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, provider.UsedCapacityBytes);
                // Giu lai gia tri cu khi provider khong tra ve, de khong xoa thong tin dang co.
                provider.AccountEmail = quota.AccountEmail ?? provider.AccountEmail;
                provider.LastSyncAt = DateTime.UtcNow;

                await db.SaveChangesAsync(ct);
                updated++;

                // Thành công -> reset bộ đếm thất bại reauth liên tiếp.
                _consecutiveReauthFailures.TryRemove(provider.Id, out _);

                await alertMonitor.ReevaluateAsync(provider.Id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "StorageCapacitySync failed for provider {ProviderId} ({ProviderName}).",
                    provider.Id, provider.Name);

                var auth = OneDriveAuthException.Find(ex);
                if (auth is OneDriveReauthRequiredException)
                {
                    int count = _consecutiveReauthFailures.AddOrUpdate(provider.Id, 1, (_, c) => c + 1);
                    if (count >= 2)
                    {
                        provider.IsActive = false;
                        provider.Status = StorageProviderStatus.ReconnectRequired;
                        await db.SaveChangesAsync(ct);
                        _consecutiveReauthFailures.TryRemove(provider.Id, out _);
                        await alertMonitor.NotifyOneDriveAuthIssueAsync(provider.Id, OneDriveAuthIssue.ReconnectRequired, ct);
                    }
                }
                else if (auth is OneDriveAppConfigException)
                {
                    var now = DateTime.UtcNow;
                    var last = _lastAppConfigAlertAt.GetOrAdd(provider.Id, DateTime.MinValue);
                    if (now - last >= TimeSpan.FromHours(24))
                    {
                        _lastAppConfigAlertAt[provider.Id] = now;
                        await alertMonitor.NotifyOneDriveAuthIssueAsync(provider.Id, OneDriveAuthIssue.AppConfigInvalid, ct);
                    }
                }
                // Transient/Unknown: không khoá, không cảnh báo — đã log ở trên, chờ lần sau.
            }
        }

        return updated;
    }
}
