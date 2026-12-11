using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

public sealed class EmailDeliveryWorker(IServiceScopeFactory scopes, ILogger<EmailDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessBatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("Email queue polling failed ({FailureCode}).", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task ProcessBatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var ids = await db.EmailDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.SentAt == null && x.NextAttemptAt <= now && (x.LeasedUntil == null || x.LeasedUntil <= now))
            .OrderBy(x => x.CreatedAt).Select(x => x.Id).Take(20).ToListAsync(ct);
        foreach (var id in ids)
        {
            // Lease one item just before sending; a slow batch must not exhaust later leases.
            now = DateTimeOffset.UtcNow;
            var lease = Guid.NewGuid(); var until = now.AddMinutes(2);
            var candidate = db.EmailDeliveries.IgnoreQueryFilters().Where(x => x.Id == id && x.SentAt == null
                && x.NextAttemptAt <= now && (x.LeasedUntil == null || x.LeasedUntil <= now));
            if (db.Database.IsRelational())
            {
                if (await candidate.ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseId, lease)
                    .SetProperty(x => x.LeasedUntil, until).SetProperty(x => x.Attempts, x => x.Attempts + 1), ct) == 0) continue;
            }
            else
            {
                var item = await candidate.SingleOrDefaultAsync(ct); if (item is null) continue;
                item.LeaseId = lease; item.LeasedUntil = until; item.Attempts++;
                await db.SaveChangesAsync(ct);
            }
            var delivery = await db.EmailDeliveries.IgnoreQueryFilters().SingleAsync(x => x.Id == id, ct);
            try
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromSeconds(30));
                var user = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(u => u.Id == delivery.RecipientUserId
                    && u.TenantId == delivery.TenantId && u.IsActive, budget.Token);
                if (user is not null)
                {
                    var email = scope.ServiceProvider.GetRequiredService<IEmailService>();
                    if (delivery.IsEmployeeActivation)
                    {
                        // Do not re-invite an account that has already accepted or changed role.
                        if (!user.EmailConfirmed && await db.UserRoles.IgnoreQueryFilters().AnyAsync(r =>
                            r.UserId == user.Id && r.Role.Name == "Employee", budget.Token)
                            && !await db.UserRoles.IgnoreQueryFilters().AnyAsync(r => r.UserId == user.Id
                                && (r.Role.Name == "SystemAdmin" || r.Role.Name == "TenantAdmin"
                                    || r.Role.Name == "Admin" || r.Role.Name == "DepartmentAdmin"), budget.Token))
                        {
                            var issuer = scope.ServiceProvider.GetRequiredService<IInvitationIssuer>();
                            var coordinator = scope.ServiceProvider.GetRequiredService<IAuthorizationMutationCoordinator>();
                            if (user.CreatedByUserId is not Guid actorId || actorId == Guid.Empty) throw new SecurityUnavailableException();
                            var version = checked(user.AuthorizationVersion + 1);
                            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                                $"offboard-invite:{delivery.Id:N}:{delivery.Attempts}:{version}"))).ToLowerInvariant();
                            string? token = null;
                            await coordinator.ExecuteAsync(new MutationRequest($"tenant:{user.TenantId}", hash, hash), actorId,
                                async tokenCt =>
                                {
                                    user.AuthorizationVersion = version;
                                    token = await issuer.IssueAsync(user, "EmployeeInvitation", TimeSpan.FromHours(48), tokenCt);
                                }, budget.Token);
                            if (string.IsNullOrEmpty(token)) throw new AuthorizationMutationPendingException();
                            await email.SendUserActivationEmailAsync(user.Email, user.FullName, token, budget.Token);
                        }
                    }
                    else await email.SendSystemNotificationAsync(user.Email, user.FullName, delivery.Title, delivery.Content, budget.Token);
                }
                delivery.SentAt = DateTimeOffset.UtcNow; delivery.LastFailureCode = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // Store a type code only, never tokens, addresses, message bodies or SMTP credentials.
                delivery.LastFailureCode = ex.GetType().Name;
                delivery.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(3600, 30 * Math.Pow(2, Math.Min(delivery.Attempts, 7))));
                logger.LogWarning("Queued email {DeliveryId} deferred ({FailureCode}).", id, delivery.LastFailureCode);
            }
            delivery.LeaseId = null; delivery.LeasedUntil = null;
            if (db.Database.IsRelational())
            {
                // A stopped/expired worker must not overwrite the new lease owner's result.
                var sentAt = delivery.SentAt; var failure = delivery.LastFailureCode; var next = delivery.NextAttemptAt;
                db.Entry(delivery).State = EntityState.Detached;
                await db.EmailDeliveries.IgnoreQueryFilters().Where(x => x.Id == id && x.LeaseId == lease)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.SentAt, sentAt).SetProperty(x => x.LastFailureCode, failure)
                        .SetProperty(x => x.NextAttemptAt, next).SetProperty(x => x.LeaseId, (Guid?)null)
                        .SetProperty(x => x.LeasedUntil, (DateTimeOffset?)null), ct);
            }
            else await db.SaveChangesAsync(ct);
        }
    }
}
