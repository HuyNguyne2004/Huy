using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Common.Services;

public static class NotificationQueue
{
    // Stage both intents in the caller's transaction. No network I/O or token storage.
    public static List<Notification> Stage(IApplicationDbContext db, IEnumerable<User> recipients,
        string title, string content, NotificationType type, bool sendEmail)
    {
        var notifications = new List<Notification>();
        foreach (var user in recipients.DistinctBy(u => u.Id))
        {
            var notice = new Notification { RecipientUserId = user.Id, Channel = NotificationChannel.InApp,
                Title = title, Content = content, Type = type };
            db.Notifications.Add(notice); notifications.Add(notice);
            if (sendEmail) db.EmailDeliveries.Add(new EmailDelivery { TenantId = user.TenantId,
                RecipientUserId = user.Id, Title = title, Content = content });
        }
        return notifications;
    }
}
