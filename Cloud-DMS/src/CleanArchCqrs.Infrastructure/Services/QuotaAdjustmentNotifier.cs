using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services;

/// <summary>
/// Service gửi thông báo In-App + SignalR Realtime + Email khi quota được điều chỉnh trực tiếp giữa các role.
/// </summary>
public class QuotaAdjustmentNotifier : IQuotaAdjustmentNotifier
{
    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly ILogger<QuotaAdjustmentNotifier> _logger;
    private readonly IHubContext<NotificationHub>? _hubContext;

    public QuotaAdjustmentNotifier(
        IApplicationDbContext context,
        IEmailService emailService,
        ILogger<QuotaAdjustmentNotifier> logger,
        IHubContext<NotificationHub>? hubContext = null)
    {
        _context = context;
        _emailService = emailService;
        _logger = logger;
        _hubContext = hubContext;
    }

    private sealed record RecipientInfo(Guid Id, string Email, string FullName);

    /// <summary>
    /// Nhận thông tin thay đổi quota người dùng 
    /// </summary>
    /// <param name="notification"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task NotifyQuotaAdjustedAsync(
        QuotaAdjustmentNotification notification,
        CancellationToken cancellationToken = default)
    {
        if (notification.OldQuotaBytes == notification.NewQuotaBytes)
        {
            return;
        }

        var recipients = await ResolveRecipientsAsync(notification, cancellationToken);
        if (recipients.Count == 0)
        {
            return;
        }

        var isIncrease = notification.NewQuotaBytes > notification.OldQuotaBytes;
        var deltaBytes = Math.Abs(notification.NewQuotaBytes - notification.OldQuotaBytes);
        var notifType = isIncrease ? NotificationType.QuotaIncreased : NotificationType.QuotaDecreased;

        var actorName = notification.ActorName;
        if (string.IsNullOrWhiteSpace(actorName) && notification.ActorUserId.HasValue)
        {
            var actorId = notification.ActorUserId.Value;
            actorName = await _context.Users
                .AsNoTracking()
                .Where(u => u.Id == actorId)
                .Select(u => (u.FirstName + " " + u.LastName).Trim())
                .FirstOrDefaultAsync(cancellationToken);
        }

        var (title, content) = BuildMessage(notification with { ActorName = actorName }, isIncrease, deltaBytes);
        var now = DateTime.UtcNow;

        var inAppNotifications = recipients.Select(r => new Notification
        {
            Id = Guid.NewGuid(),
            RecipientUserId = r.Id,
            Channel = NotificationChannel.InApp,
            Type = notifType,
            Title = title,
            Content = content,
            IsRead = false,
            CreatedAt = now
        }).ToList();

        await _context.Notifications.AddRangeAsync(inAppNotifications, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        foreach (var notif in inAppNotifications)
        {
            await SendSignalRBestEffortAsync(notif, cancellationToken);
        }

        foreach (var recipient in recipients)
        {
            if (string.IsNullOrWhiteSpace(recipient.Email))
            {
                continue;
            }

            try
            {
                using var emailBudget = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await _emailService.SendSystemNotificationAsync(
                    recipient.Email,
                    string.IsNullOrWhiteSpace(recipient.FullName) ? recipient.Email : recipient.FullName,
                    title,
                    content,
                    emailBudget.Token);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "[QuotaAdjustment] Không thể gửi email thông báo điều chỉnh quota tới user {UserId}.",
                    recipient.Id);
            }
        }
    }

    /// <summary>
    /// Lọc thông tin người nhận 
    /// </summary>
    /// <param name="notification"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    private async Task<List<RecipientInfo>> ResolveRecipientsAsync(
        QuotaAdjustmentNotification notification,
        CancellationToken cancellationToken)
    {
        IQueryable<User> query = notification.Scope switch
        {
            QuotaAdjustmentScope.Tenant => _context.Users
                .AsNoTracking()
                .Where(u => u.IsActive
                    && u.TenantId == notification.TargetId
                    && u.UserRoles.Any(ur => ur.Role.Name == QuotaAccountRoles.TenantAdmin)),

            QuotaAdjustmentScope.Department or QuotaAdjustmentScope.DepartmentShared => _context.Users
                .AsNoTracking()
                .Where(DepartmentLeadPredicates.IsActiveLeadOf(notification.TargetId)),

            QuotaAdjustmentScope.User => _context.Users
                .AsNoTracking()
                .Where(u => u.IsActive && u.Id == notification.TargetId),

            _ => _context.Users.AsNoTracking().Where(_ => false)
        };

        if (notification.ActorUserId.HasValue)
        {
            var actorId = notification.ActorUserId.Value;
            query = query.Where(u => u.Id != actorId);
        }

        var rows = await query
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.FirstName,
                u.LastName
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new RecipientInfo(r.Id, r.Email, $"{r.FirstName} {r.LastName}".Trim()))
            .ToList();
    }

    /// <summary>
    /// Làm phần thông sinh ra các câu thông báo 
    /// </summary>
    /// <param name="notification"></param>
    /// <param name="isIncrease"></param>
    /// <param name="deltaBytes"></param>
    /// <returns></returns>
    private static (string Title, string Content) BuildMessage(
        QuotaAdjustmentNotification notification,
        bool isIncrease,
        long deltaBytes)
    {
        var verbTitle = isIncrease ? "Tăng" : "Giảm";
        var verbLower = isIncrease ? "tăng" : "giảm";
        var sign = isIncrease ? "+" : "-";

        var oldText = ByteFormatter.Format(notification.OldQuotaBytes);
        var newText = ByteFormatter.Format(notification.NewQuotaBytes);
        var deltaText = ByteFormatter.Format(deltaBytes);
        var actorText = string.IsNullOrWhiteSpace(notification.ActorName)
            ? "Quản trị viên"
            : notification.ActorName.Trim();

        var (title, body) = notification.Scope switch
        {
            QuotaAdjustmentScope.Tenant => (
                $"[{verbTitle} quota tổ chức] {notification.TargetName}",
                $"Dung lượng tổ chức {notification.TargetName} đã được {verbLower}: {oldText} → {newText} ({sign}{deltaText}) bởi {actorText}."
            ),
            QuotaAdjustmentScope.Department => (
                $"[{verbTitle} quota phòng ban] {notification.TargetName}",
                $"Dung lượng phòng ban {notification.TargetName} đã được {verbLower}: {oldText} → {newText} ({sign}{deltaText}) bởi {actorText}."
            ),
            QuotaAdjustmentScope.DepartmentShared => (
                $"[{verbTitle} quota kho chung] {notification.TargetName}",
                $"Dung lượng kho dùng chung phòng ban {notification.TargetName} đã được {verbLower}: {oldText} → {newText} ({sign}{deltaText}) bởi {actorText}."
            ),
            QuotaAdjustmentScope.User => (
                $"[{verbTitle} quota cá nhân] {newText}",
                $"Dung lượng lưu trữ cá nhân của bạn đã được {verbLower}: {oldText} → {newText} ({sign}{deltaText}) bởi {actorText}."
            ),
            _ => (
                $"[{verbTitle} quota] {notification.TargetName}",
                $"Dung lượng của {notification.TargetName} đã được {verbLower}: {oldText} → {newText} ({sign}{deltaText}) bởi {actorText}."
            )
        };

        if (!string.IsNullOrWhiteSpace(notification.Reason))
        {
            body = $"{body}\nLý do: {notification.Reason.Trim()}";
        }

        return (title, body);
    }
    /// <summary>
    /// Gủi real time thông báo
    /// </summary>
    /// <param name="notif"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    private async Task SendSignalRBestEffortAsync(Notification notif, CancellationToken cancellationToken)
    {
        if (_hubContext == null)
        {
            return;
        }

        try
        {
            await _hubContext.Clients.User(notif.RecipientUserId.ToString())
                .SendAsync("ReceiveNotification", new
                {
                    id = notif.Id,
                    title = notif.Title,
                    content = notif.Content,
                    type = notif.Type.ToString(),
                    createdAt = notif.CreatedAt,
                    relatedQuotaRequestId = notif.RelatedQuotaRequestId,
                    relatedFileId = notif.RelatedFileId
                }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[SignalR] Không thể gửi thông báo điều chỉnh quota realtime tới user {UserId}.",
                notif.RecipientUserId);
        }
    }
}
