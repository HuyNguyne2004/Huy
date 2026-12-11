using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services;

/// <summary>
/// Implementation của <see cref="ISystemNotifier"/>. Tạo Notification InApp cho mỗi người nhận,
/// SaveChanges một lần, sau đó gửi email và bắn SignalR best-effort.
/// </summary>
public class SystemNotifier : ISystemNotifier
{
    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly IHubContext<NotificationHub>? _hubContext;
    private readonly ILogger<SystemNotifier> _logger;

    public SystemNotifier(
        IApplicationDbContext context,
        IEmailService emailService,
        ILogger<SystemNotifier> logger)
        : this(context, emailService, null, logger)
    {
    }

    public SystemNotifier(
        IApplicationDbContext context,
        IEmailService emailService,
        IHubContext<NotificationHub>? hubContext,
        ILogger<SystemNotifier> logger)
    {
        _context = context;
        _emailService = emailService;
        _hubContext = hubContext;
        _logger = logger;
    }

    public Task NotifyAsync(
        IReadOnlyCollection<User> recipients,
        string title,
        string content,
        NotificationType type,
        CancellationToken ct = default)
        => NotifyAsync(recipients, title, content, type, sendEmail: true, ct);

    public async Task NotifyAsync(
        IReadOnlyCollection<User> recipients,
        string title,
        string content,
        NotificationType type,
        bool sendEmail,
        CancellationToken ct = default)
    {
        if (recipients.Count == 0)
            return;

        var notifications = NotificationQueue.Stage(_context, recipients, title, content, type, sendEmail);

        // Lưu tất cả trong một lần.
        await _context.SaveChangesAsync(ct);
        await PublishRealtimeAsync(notifications, ct);
        // SMTP is owned by EmailDeliveryWorker, never awaited by the caller.
    }

    public async Task PublishRealtimeAsync(IReadOnlyCollection<Notification> notifications, CancellationToken ct = default)
    {
        // Bắn SignalR realtime best-effort cho người nhận
        if (_hubContext != null)
        {
            foreach (var notif in notifications)
            {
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
                        }, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[SignalR] Không thể gửi thông báo thời gian thực tới user {UserId}.", notif.RecipientUserId);
                }
            }
        }

    }
}
