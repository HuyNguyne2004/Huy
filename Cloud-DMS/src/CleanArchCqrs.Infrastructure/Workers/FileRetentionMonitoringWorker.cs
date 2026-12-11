using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Background worker giám sát vòng đời thời hạn lưu trữ tệp tin:
/// 1. Gửi cảnh báo nhiều mốc (mặc định 7, 3 và 1 ngày) cho Chủ sở hữu và digest cho TenantAdmin.
/// 2. Khi tệp chạm mốc hết hạn, chuyển tệp vào Thùng rác (Binned) dưới danh nghĩa hệ thống
///    (không xóa vật lý, không trả Quota ngay); TrashPurgeWorker sẽ xóa vĩnh viễn sau 30 ngày.
/// </summary>
public sealed class FileRetentionMonitoringWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _configuration;
    private readonly ILogger<FileRetentionMonitoringWorker> _logger;

    public FileRetentionMonitoringWorker(
        IServiceScopeFactory scopes,
        IConfiguration configuration,
        ILogger<FileRetentionMonitoringWorker> logger)
    {
        _scopes = scopes;
        _configuration = configuration;
        _logger = logger;
    }

    private sealed record ReminderPlan(
        Guid FileId, Guid TenantId, Guid OwnerId, string Name, long SizeBytes,
        DateTimeOffset ExpiresAt, int TargetStage, int DaysRemaining);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalMinutes = _configuration.GetValue<int?>("RetentionSettings:CheckIntervalMinutes") ?? 60;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, intervalMinutes)));
        do
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                await ProcessRetentionMonitoringAsync(now, stoppingToken);
                await ProcessExpiredFilesBinningAsync(now, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi xảy ra trong quá trình quét vòng đời thời hạn lưu trữ tệp tin.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private int[] ReminderStages()
    {
        var stages = _configuration.GetSection("RetentionSettings:ReminderStages").Get<int[]>();
        if (stages is null || stages.Length == 0) stages = new[] { 7, 3, 1 };
        return stages.Where(s => s > 0).Distinct().OrderByDescending(s => s).ToArray();
    }

    private string? DisplayTimeZoneId()
        => _configuration["RetentionSettings:DisplayTimeZone"];

    /// <summary>
    /// Quét tệp sắp hết hạn và gửi cảnh báo theo từng mốc. Public để phục vụ kiểm thử đơn vị.
    /// Trả về số cảnh báo (notification) tạo cho Chủ sở hữu.
    /// </summary>
    public async Task<int> ProcessRetentionMonitoringAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var storageLease = await StorageOperations.StorageOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (storageLease is null) return 0;
        ct = StorageOperations.StorageOperationGate.Cancellation(storageLease, ct);

        var stages = ReminderStages();
        var maxStage = stages.Max();
        var minStage = stages.Min();
        var tzId = DisplayTimeZoneId();
        var threshold = nowUtc.AddDays(maxStage);

        // Lọc thô tại DB: tệp Active sắp hết hạn, chưa nhắc tới mốc gấp nhất.
        var candidates = await db.FileEntries.AsNoTracking()
            .Where(f => f.Lifecycle == FileLifecycle.Active
                     && !f.IsDeleted
                     && f.ExpiresAt.HasValue
                     && f.ExpiresAt.Value <= threshold
                     && f.ExpiresAt.Value > nowUtc
                     && (f.ExpiryReminderStage == null || f.ExpiryReminderStage > minStage))
            .OrderBy(f => f.ExpiresAt)
            .Take(500)
            .Select(f => new
            {
                f.Id,
                f.TenantId,
                f.OwnerId,
                f.Name,
                f.SizeBytes,
                ExpiresAt = f.ExpiresAt!.Value,
                f.ExpiryReminderStage
            })
            .ToListAsync(ct);

        if (candidates.Count == 0) return 0;

        // Xác định chính xác mốc cần nhắc cho từng tệp (mốc gấp nhất mà tệp đã chạm tới).
        var toRemind = new List<ReminderPlan>();
        foreach (var f in candidates)
        {
            var daysRemaining = (int)Math.Ceiling((f.ExpiresAt - nowUtc).TotalDays);
            if (daysRemaining < 0) continue; // đã hết hạn — do luồng binning xử lý

            // mốc nhỏ nhất (gấp nhất) mà daysRemaining <= mốc
            var applicable = stages.Where(s => daysRemaining <= s);
            if (!applicable.Any()) continue;
            var target = applicable.Min();

            if (f.ExpiryReminderStage == null || f.ExpiryReminderStage > target)
            {
                toRemind.Add(new ReminderPlan(
                    f.Id, f.TenantId, f.OwnerId, f.Name, f.SizeBytes,
                    f.ExpiresAt, target, Math.Max(1, daysRemaining)));
            }
        }

        if (toRemind.Count == 0) return 0;

        // Preload chủ sở hữu (tránh N+1)
        var ownerIds = toRemind.Select(x => x.OwnerId).Distinct().ToList();
        var owners = await db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email, u.FullName, u.IsActive })
            .ToDictionaryAsync(u => u.Id, ct);

        var notifications = new List<Notification>();

        // 1. Cảnh báo cho từng Chủ sở hữu (gom nhóm theo người)
        foreach (var og in toRemind.GroupBy(x => x.OwnerId))
        {
            var files = og.OrderBy(x => x.DaysRemaining).ToList();
            var mostUrgent = files[0];
            var count = files.Count;
            var content = count == 1
                ? $"Tệp tin '{mostUrgent.Name}' của bạn sẽ hết hạn lưu trữ vào {DisplayTime.FormatDate(mostUrgent.ExpiresAt, tzId)} (còn {mostUrgent.DaysRemaining} ngày). Khi hết hạn, tệp sẽ được chuyển vào Thùng rác và xóa vĩnh viễn sau {DriveDefaults.TrashRetentionDays} ngày. Vui lòng tải về sao lưu hoặc gia hạn nếu cần giữ lại."
                : $"Bạn có {count} tệp tin sắp hết hạn lưu trữ (gấp nhất còn {mostUrgent.DaysRemaining} ngày). Khi hết hạn, tệp sẽ được chuyển vào Thùng rác. Vui lòng kiểm tra danh sách tệp sắp hết hạn để tải về sao lưu hoặc gia hạn.";

            notifications.Add(new Notification
            {
                RecipientUserId = og.Key,
                Channel = NotificationChannel.InApp,
                Type = NotificationType.FileExpiring,
                RelatedFileId = count == 1 ? mostUrgent.FileId : null,
                Title = "Cảnh báo: Tệp tin sắp hết hạn lưu trữ",
                Content = content,
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            });
        }

        // 2. Digest Quota cho TenantAdmin (giới hạn tần suất theo AdminDigestIntervalHours)
        var adminDigestHours = _configuration.GetValue<int?>("RetentionSettings:AdminDigestIntervalHours") ?? 24;
        var digestCutoff = nowUtc.AddHours(-adminDigestHours).UtcDateTime;
        foreach (var tenantId in toRemind.Select(x => x.TenantId).Distinct())
        {
            var tenantScope = db.FileEntries.AsNoTracking()
                .Where(f => f.TenantId == tenantId
                         && f.Lifecycle == FileLifecycle.Active
                         && !f.IsDeleted
                         && f.ExpiresAt.HasValue
                         && f.ExpiresAt.Value <= threshold
                         && f.ExpiresAt.Value > nowUtc);

            var tenantCount = await tenantScope.CountAsync(ct);
            if (tenantCount == 0) continue;
            var tenantBytes = await tenantScope.SumAsync(f => f.SizeBytes, ct);

            var adminIds = await db.UserRoles.AsNoTracking()
                .Where(ur => ur.Role.Name == "TenantAdmin" && ur.User.TenantId == tenantId && ur.User.IsActive)
                .Select(ur => ur.UserId)
                .Distinct()
                .ToListAsync(ct);

            foreach (var adminId in adminIds)
            {
                // Digest được đánh dấu bằng Type=FileExpiring và RelatedFileId=null.
                var lastDigest = await db.Notifications.AsNoTracking()
                    .Where(n => n.RecipientUserId == adminId
                             && n.Type == NotificationType.FileExpiring
                             && n.RelatedFileId == null)
                    .OrderByDescending(n => n.CreatedAt)
                    .Select(n => (DateTime?)n.CreatedAt)
                    .FirstOrDefaultAsync(ct);

                if (lastDigest.HasValue && lastDigest.Value > digestCutoff) continue;

                notifications.Add(new Notification
                {
                    RecipientUserId = adminId,
                    Channel = NotificationChannel.InApp,
                    Type = NotificationType.FileExpiring,
                    RelatedFileId = null,
                    Title = "Báo cáo tệp tin sắp hết hạn lưu trữ",
                    Content = $"Tổ chức của bạn có {tenantCount} tệp tin (tổng {FormatBytes(tenantBytes)}) sắp hết hạn lưu trữ trong {maxStage} ngày tới. Bạn có thể kiểm tra và giải phóng dung lượng trong mục Quản trị lưu trữ.",
                    IsRead = false,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        // 3. Ghi Notification + cập nhật mốc đã nhắc NGUYÊN TỬ trong một transaction.
        var warnedIdsByStage = toRemind
            .GroupBy(x => x.TargetStage)
            .ToDictionary(g => g.Key, g => g.Select(x => x.FileId).ToList());

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Notifications.AddRange(notifications);
            await db.SaveChangesAsync(ct);

            foreach (var (stage, ids) in warnedIdsByStage)
            {
                await db.FileEntries
                    .Where(f => ids.Contains(f.Id))
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(f => f.ExpiryReminderStage, stage)
                        .SetProperty(f => f.ExpiryWarningSentAt, nowUtc), ct);
            }

            await tx.CommitAsync(ct);
        });

        // 4. Realtime + Email (best-effort, sau khi đã commit)
        await DispatchRealtimeAsync(scope, notifications, ct);
        await SendReminderEmailsAsync(scope, db, toRemind, owners.ToDictionary(k => k.Key, v => (v.Value.Email, v.Value.FullName, v.Value.IsActive)), tzId, ct);

        _logger.LogInformation("FileRetentionMonitoringWorker đã gửi cảnh báo hết hạn cho {Count} tệp tin.", toRemind.Count);
        return notifications.Count;
    }

    /// <summary>
    /// Chuyển các tệp đã hết hạn vào Thùng rác (Binned) dưới danh nghĩa hệ thống. Public để kiểm thử.
    /// Không xóa vật lý và không trả Quota ngay — TrashPurgeWorker xử lý sau 30 ngày.
    /// </summary>
    public async Task<int> ProcessExpiredFilesBinningAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var storageLease = await StorageOperations.StorageOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (storageLease is null) return 0;
        ct = StorageOperations.StorageOperationGate.Cancellation(storageLease, ct);

        var minHours = _configuration.GetValue<int?>("RetentionSettings:MinHoursAfterLastReminderBeforeBin") ?? 24;
        var reminderCutoff = nowUtc.AddHours(-minHours);
        var tzId = DisplayTimeZoneId();

        // Chỉ đưa vào thùng rác tệp đã được nhắc ít nhất 1 lần và cách lần nhắc cuối >= minHours.
        var expiredFiles = await db.FileEntries
            .Where(f => f.Lifecycle == FileLifecycle.Active
                     && !f.IsDeleted
                     && f.ExpiresAt.HasValue
                     && f.ExpiresAt.Value <= nowUtc
                     && f.ExpiryReminderStage != null
                     && f.ExpiryWarningSentAt != null
                     && f.ExpiryWarningSentAt <= reminderCutoff)
            .OrderBy(f => f.ExpiresAt)
            .Take(500)
            .ToListAsync(ct);

        if (expiredFiles.Count == 0) return 0;

        var lockGuard = scope.ServiceProvider.GetService<IHandoverLockGuard>();

        var notifications = new List<Notification>();
        var binnedForEmail = new List<(Guid OwnerId, BinnedFileEmailItem Item)>();
        var binnedIds = new List<Guid>();
        var nowDateTime = nowUtc.UtcDateTime;
        var purgeAt = nowUtc.AddDays(DriveDefaults.TrashRetentionDays);

        foreach (var file in expiredFiles)
        {
            // Bỏ qua tệp trong thư mục đang bị khóa bàn giao — để chu kỳ sau xử lý.
            if (lockGuard is not null)
            {
                try { await lockGuard.EnsureNotLockedAsync(file.FolderId, ct); }
                catch (Application.Common.Exceptions.BusinessRuleException) { continue; }
            }

            // Chuyển trạng thái sang Binned (mirror luồng Thùng rác chuẩn), item ở tầng trên cùng.
            file.Lifecycle = FileLifecycle.Binned;
            file.IsDeleted = true;
            file.DeletedAt = nowDateTime;
            file.DeletedByUserId = null; // hệ thống
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            file.ActiveSearchGenerationId = null;

            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = file.TenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentBinned",
                IdempotencyKey = $"expire-bin:{file.Id}:{file.DocumentVersion}",
                Payload = JsonSerializer.Serialize(new { file.Id, file.DocumentVersion, file.AuthorizationVersion })
            });

            db.AuditLogs.Add(new AuditLog
            {
                TenantId = file.TenantId,
                UserId = file.OwnerId,
                Action = "FileExpiredMovedToTrash",
                EntityName = "FileEntry",
                EntityId = file.Id,
                Details = $"Hệ thống tự động chuyển tệp '{file.Name}' vào Thùng rác do hết hạn lưu trữ ({DisplayTime.FormatDateTime(file.ExpiresAt!.Value, tzId)}). Sẽ xóa vĩnh viễn sau {DriveDefaults.TrashRetentionDays} ngày.",
            });

            notifications.Add(new Notification
            {
                RecipientUserId = file.OwnerId,
                Channel = NotificationChannel.InApp,
                Type = NotificationType.FileExpiredBinned,
                RelatedFileId = file.Id,
                Title = "Tệp tin đã hết hạn và chuyển vào Thùng rác",
                Content = $"Tệp tin '{file.Name}' đã hết hạn lưu trữ và được chuyển vào Thùng rác. Tệp sẽ bị xóa vĩnh viễn vào {DisplayTime.FormatDate(purgeAt, tzId)}. Bạn có thể khôi phục trước thời điểm này.",
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            });

            binnedIds.Add(file.Id);
            binnedForEmail.Add((file.OwnerId, new BinnedFileEmailItem(file.Name, file.ExpiresAt!.Value, purgeAt)));
        }

        if (binnedIds.Count == 0) return 0;

        db.Notifications.AddRange(notifications);
        await db.SaveChangesAsync(ct);

        // Realtime + email (best-effort)
        await DispatchRealtimeAsync(scope, notifications, ct);

        var emailService = scope.ServiceProvider.GetService<IEmailService>();
        if (emailService is not null)
        {
            var ownerIds = binnedForEmail.Select(x => x.OwnerId).Distinct().ToList();
            var owners = await db.Users.AsNoTracking()
                .Where(u => ownerIds.Contains(u.Id) && u.IsActive)
                .Select(u => new { u.Id, u.Email, u.FullName })
                .ToDictionaryAsync(u => u.Id, ct);

            foreach (var og in binnedForEmail.GroupBy(x => x.OwnerId))
            {
                if (!owners.TryGetValue(og.Key, out var owner) || string.IsNullOrWhiteSpace(owner.Email)) continue;
                try
                {
                    await emailService.SendFilesMovedToTrashAsync(
                        owner.Email, owner.FullName, og.Select(x => x.Item).ToList(), tzId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Gmail] Lỗi gửi email thông báo tệp hết hạn chuyển vào thùng rác tới user {UserId}", og.Key);
                }
            }
        }

        _logger.LogInformation("FileRetentionMonitoringWorker đã chuyển {Count} tệp hết hạn vào Thùng rác.", binnedIds.Count);
        return binnedIds.Count;
    }

    private async Task DispatchRealtimeAsync(IServiceScope scope, List<Notification> notifications, CancellationToken ct)
    {
        if (notifications.Count == 0) return;
        var hubContext = scope.ServiceProvider.GetService<IHubContext<NotificationHub>>();
        if (hubContext is null) return;

        foreach (var notif in notifications)
        {
            try
            {
                await hubContext.Clients.User(notif.RecipientUserId.ToString())
                    .SendAsync("ReceiveNotification", new
                    {
                        id = notif.Id,
                        title = notif.Title,
                        content = notif.Content,
                        type = notif.Type.ToString(),
                        relatedFileId = notif.RelatedFileId,
                        createdAt = notif.CreatedAt
                    }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SignalR] Lỗi gửi thông báo vòng đời tệp tới user {UserId}", notif.RecipientUserId);
            }
        }
    }

    private async Task SendReminderEmailsAsync(
        IServiceScope scope,
        AppDbContext db,
        List<ReminderPlan> toRemind,
        IReadOnlyDictionary<Guid, (string? Email, string FullName, bool IsActive)> owners,
        string? tzId,
        CancellationToken ct)
    {
        var emailService = scope.ServiceProvider.GetService<IEmailService>();
        if (emailService is null) return;

        foreach (var og in toRemind.GroupBy(x => x.OwnerId))
        {
            if (!owners.TryGetValue(og.Key, out var owner) || !owner.IsActive || string.IsNullOrWhiteSpace(owner.Email))
                continue;
            try
            {
                var items = og.OrderBy(x => x.ExpiresAt)
                    .Select(x => new ExpiringFileEmailItem(x.Name, x.ExpiresAt, x.DaysRemaining))
                    .ToList();
                await emailService.SendExpiringFilesDigestAsync(owner.Email!, owner.FullName, items, tzId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Gmail] Lỗi gửi email cảnh báo tệp sắp hết hạn tới user {UserId}", og.Key);
            }
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double len = bytes;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }
}
