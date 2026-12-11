using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Locking;

/// <summary>
/// Task-7: kiểm chứng SystemNotifier — tạo InApp row per recipient và email best-effort.
/// </summary>
public class SystemNotifierTests
{
    private readonly Mock<IEmailService> _emailMock = new();
    private readonly Mock<ILogger<SystemNotifier>> _loggerMock = new();

    private SystemNotifier CreateNotifier(Infrastructure.Persistence.AppDbContext ctx)
        => new(ctx, _emailMock.Object, _loggerMock.Object);

    private static User MakeUser(string name = "Người Dùng") => new()
    {
        Id = Guid.NewGuid(),
        FirstName = name,
        LastName = string.Empty,
        Email = $"{Guid.NewGuid():N}@test.com",
        IsActive = true
    };

    [Fact]
    public async Task Notify_CreatesInAppRowPerRecipient_WithType()
    {
        using var ctx = TestDbContextFactory.Create();
        var u1 = MakeUser("A");
        var u2 = MakeUser("B");
        ctx.Users.AddRange(u1, u2);
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx);
        await notifier.NotifyAsync(
            new[] { u1, u2 },
            "Tiêu đề test",
            "Nội dung test",
            NotificationType.QuotaLocked);

        var rows = await ctx.Notifications.ToListAsync();
        rows.Should().HaveCount(2);
        rows.Should().AllSatisfy(n =>
        {
            n.Channel.Should().Be(NotificationChannel.InApp);
            n.Type.Should().Be(NotificationType.QuotaLocked);
            n.Title.Should().Be("Tiêu đề test");
            n.IsRead.Should().BeFalse();
        });
        rows.Select(n => n.RecipientUserId).Should().BeEquivalentTo(new[] { u1.Id, u2.Id });
        (await ctx.EmailDeliveries.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Notify_EmailThrows_RowsStillSaved_NoException()
    {
        using var ctx = TestDbContextFactory.Create();
        var user = MakeUser("C");
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();

        _emailMock
            .Setup(e => e.SendSystemNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP fail"));

        var notifier = CreateNotifier(ctx);

        // Không được ném exception dù email lỗi
        await notifier.Invoking(n => n.NotifyAsync(
                new[] { user },
                "Tiêu đề",
                "Nội dung",
                NotificationType.QuotaLocked))
            .Should().NotThrowAsync();

        // Row vẫn phải được lưu
        var rows = await ctx.Notifications.ToListAsync();
        rows.Should().HaveCount(1);
        rows[0].RecipientUserId.Should().Be(user.Id);
        ctx.EmailDeliveries.Should().ContainSingle();
        _emailMock.VerifyNoOtherCalls();
    }

    // @ears EARS-27 (v2.0.0): sendEmail=false chỉ tạo in-app, không gọi email.
    [Fact]
    public async Task Notify_SendEmailFalse_CreatesInApp_NoEmail()
    {
        using var ctx = TestDbContextFactory.Create();
        var user = MakeUser("D");
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx);
        await notifier.NotifyAsync(
            new[] { user },
            "Bàn giao",
            "Bạn được bàn giao tài liệu",
            NotificationType.HandoverReceived,
            ct: default,
            sendEmail: false);

        // In-app row vẫn được tạo
        var rows = await ctx.Notifications.ToListAsync();
        rows.Should().HaveCount(1);
        rows[0].Type.Should().Be(NotificationType.HandoverReceived);
        ctx.EmailDeliveries.Should().BeEmpty();

        // Không gọi email
        _emailMock.Verify(
            e => e.SendSystemNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // @ears EARS-27: mặc định (sendEmail=true) vẫn gửi email.
    [Fact]
    public async Task Notify_Default_QueuesEmailWithoutAwaitingSmtp()
    {
        using var ctx = TestDbContextFactory.Create();
        var user = MakeUser("E");
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx);
        await notifier.NotifyAsync(
            new[] { user },
            "Tiêu đề",
            "Nội dung",
            NotificationType.General);

        _emailMock.Verify(
            e => e.SendSystemNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        var delivery = await ctx.EmailDeliveries.SingleAsync();
        delivery.RecipientUserId.Should().Be(user.Id);
        delivery.Title.Should().Be("Tiêu đề");
        delivery.SentAt.Should().BeNull();
    }
}
