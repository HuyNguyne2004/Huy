using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CleanArchCqrs.Tests.UserLifecycle;

public sealed class EmailDeliveryWorkerTests
{
    private static EmailDeliveryWorker Worker(AppDbContext db, IEmailService email, IInvitationIssuer? issuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        var services = new ServiceCollection().AddSingleton(db).AddSingleton(email);
        if (issuer is not null) services.AddSingleton(issuer);
        if (coordinator is not null) services.AddSingleton(coordinator);
        var provider = services.BuildServiceProvider();
        return new(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailDeliveryWorker>.Instance);
    }

    [Fact]
    public async Task FailedEmailIsRetainedAndRetried_WithoutRedeliveringCompletedItems()
    {
        using var db = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "recipient@example.test", "Test", "User", null);
        db.Users.Add(user);
        NotificationQueue.Stage(db, [user], "Title", "Content", NotificationType.HandoverReceived, true);
        await db.SaveChangesAsync();
        var email = new Mock<IEmailService>();
        email.SetupSequence(e => e.SendSystemNotificationAsync(user.Email, user.FullName, "Title", "Content", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("private SMTP credentials"))
            .Returns(Task.CompletedTask);
        var worker = Worker(db, email.Object);
        await worker.ProcessBatchAsync(default);
        var delivery = await db.EmailDeliveries.SingleAsync();
        Assert.Null(delivery.SentAt); Assert.Equal(1, delivery.Attempts); Assert.Null(delivery.LeaseId);
        Assert.Equal(nameof(InvalidOperationException), delivery.LastFailureCode);
        Assert.True(delivery.NextAttemptAt > DateTimeOffset.UtcNow);
        await worker.ProcessBatchAsync(default);
        email.Verify(e => e.SendSystemNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        delivery.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(-1); await db.SaveChangesAsync();
        await worker.ProcessBatchAsync(default); await worker.ProcessBatchAsync(default);
        Assert.NotNull(delivery.SentAt); Assert.Equal(2, delivery.Attempts); Assert.Null(delivery.LastFailureCode);
        email.Verify(e => e.SendSystemNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Single(db.Notifications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeasedItemsAreSkippedUntilLeaseExpires(bool expired)
    {
        using var db = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "recipient@example.test", "Test", "User", null); db.Users.Add(user);
        var delivery = new EmailDelivery { TenantId = user.TenantId, RecipientUserId = user.Id, LeaseId = Guid.NewGuid(),
            LeasedUntil = DateTimeOffset.UtcNow.AddMinutes(expired ? -1 : 1) };
        db.EmailDeliveries.Add(delivery); await db.SaveChangesAsync();
        var email = new Mock<IEmailService>(); await Worker(db, email.Object).ProcessBatchAsync(default);
        Assert.Equal(expired, delivery.SentAt.HasValue);
        email.Verify(e => e.SendSystemNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), expired ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task ActivationTokensAreIssuedOnlyInWorker_AndNeverPersistedInDelivery()
    {
        using var db = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "recipient@example.test", "Test", "User", null) { CreatedByUserId = Guid.NewGuid() };
        var role = new Role(Guid.NewGuid(), "Employee", "Employee"); db.Users.Add(user); db.Roles.Add(role);
        db.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id));
        var delivery = new EmailDelivery { TenantId = user.TenantId, RecipientUserId = user.Id, IsEmployeeActivation = true };
        db.EmailDeliveries.Add(delivery); await db.SaveChangesAsync();
        var issuer = new Mock<IInvitationIssuer>();
        issuer.Setup(x => x.IssueAsync(user, "EmployeeInvitation", TimeSpan.FromHours(48), It.IsAny<CancellationToken>()))
            .ReturnsAsync("ephemeral-token");
        var coordinator = new Mock<IAuthorizationMutationCoordinator>();
        coordinator.Setup(x => x.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
            It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest request, Guid actor, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            { await persist(ct); await db.SaveChangesAsync(ct); return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Pending); });
        var email = new Mock<IEmailService>();
        await Worker(db, email.Object, issuer.Object, coordinator.Object).ProcessBatchAsync(default);
        email.Verify(e => e.SendUserActivationEmailAsync(user.Email, user.FullName, "ephemeral-token", It.IsAny<CancellationToken>()), Times.Once);
        Assert.NotNull(delivery.SentAt); Assert.Empty(delivery.Content); Assert.Empty(delivery.Title);
        Assert.Equal(2, user.AuthorizationVersion);
        await Worker(db, email.Object, issuer.Object, coordinator.Object).ProcessBatchAsync(default);
        issuer.Verify(x => x.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("different-tenant")]
    [InlineData("accepted")]
    [InlineData("changed-role")]
    [InlineData("mixed-admin-role")]
    public async Task StaleActivationIntentsDoNotInviteIneligibleAccounts(string change)
    {
        using var db = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "recipient@example.test", "Test", "User", null);
        db.Users.Add(user);
        var delivery = new EmailDelivery { TenantId = change == "different-tenant" ? Guid.NewGuid() : user.TenantId,
            RecipientUserId = user.Id, IsEmployeeActivation = true };
        if (change == "disabled") user.IsActive = false;
        if (change == "accepted") user.EmailConfirmed = true;
        if (change == "mixed-admin-role")
        {
            var employee = new Role(Guid.NewGuid(), "Employee", "Employee");
            var admin = new Role(Guid.NewGuid(), "TenantAdmin", "Admin");
            db.Roles.AddRange(employee, admin);
            db.UserRoles.AddRange(new UserRole(Guid.NewGuid(), user.Id, employee.Id), new UserRole(Guid.NewGuid(), user.Id, admin.Id));
        }
        db.EmailDeliveries.Add(delivery); await db.SaveChangesAsync();
        var email = new Mock<IEmailService>(MockBehavior.Strict);
        await Worker(db, email.Object).ProcessBatchAsync(default);
        Assert.NotNull(delivery.SentAt); email.VerifyNoOtherCalls();
    }
}
