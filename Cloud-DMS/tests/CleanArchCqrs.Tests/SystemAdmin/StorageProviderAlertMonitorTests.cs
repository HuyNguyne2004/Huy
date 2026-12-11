using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class StorageProviderAlertMonitorTests
{
    private static readonly Guid SysAdminRoleId = Guid.NewGuid();

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static StorageProvider MakeProvider(long totalBytes, long usedBytes, long externalUsed = 0) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "TestProvider",
            TotalCapacityBytes = totalBytes,
            UsedCapacityBytes = usedBytes,
            ExternalUsedBytes = externalUsed,
            IsActive = true
        };

    private static User MakeSystemAdmin(bool isActive = true, Role? sharedRole = null)
    {
        var userId = Guid.NewGuid();
        var role = sharedRole ?? new Role(SysAdminRoleId, "SystemAdmin", null, null);
        var userRole = new UserRole(Guid.NewGuid(), userId, SysAdminRoleId) { Role = role };
        return new User(null, null, $"{userId}@admin.com", "Admin", "User", null)
        {
            Id = userId,
            IsActive = isActive,
            UserRoles = new List<UserRole> { userRole }
        };
    }

    private static QuotaAllocation MakeTenantAlloc(Guid providerId, long granted, long used) =>
        new()
        {
            Id = Guid.NewGuid(),
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = Guid.NewGuid(),
            StorageProviderId = providerId,
            GrantedBytes = granted,
            UsedBytes = used
        };

    private static StorageProviderAlertMonitor CreateMonitor(
        Infrastructure.Persistence.AppDbContext db,
        Mock<ISystemNotifier> notifierMock) =>
        new(db, notifierMock.Object, NullLogger<StorageProviderAlertMonitor>.Instance);

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reevaluate_RealFreeBelowPromised_NotifiesSystemAdminsOnce()
    {
        // Gọi 2 lần → chỉ 1 thông báo (lần 2 notice đã tồn tại)
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        // Provider: total=100GB, used=0, external=0
        // Alloc: granted=90GB, used=0 → promisedUnused=90GB > realFree=100GB … wait
        // Để short: realFree < promisedUnused
        // realFree = total - external - used = 100 - 0 - 10 = 90
        // promisedUnused = granted - used = 95 - 0 = 95 → 90 < 95 → isShort=true
        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 10 * gb);
        var admin = MakeSystemAdmin();
        var alloc = MakeTenantAlloc(provider.Id, 95 * gb, 0);

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id);
        await monitor.ReevaluateAsync(provider.Id); // gọi lần 2 → notice đã có, không gửi lại

        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Once);

        var notices = await db.QuotaLockNotices.ToListAsync();
        notices.Should().ContainSingle(n =>
            n.SubjectKind == LockSubjectKind.StorageProvider &&
            n.SubjectId == provider.Id &&
            n.Reason == LockNoticeReason.ProviderShort);
    }

    [Fact]
    public async Task Reevaluate_ShortResolved_SendsRecoveredOnce_AndDeletesNotice()
    {
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 10 * gb);
        var admin = MakeSystemAdmin();
        var alloc = MakeTenantAlloc(provider.Id, 95 * gb, 0);

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        // Tạo trạng thái short
        await monitor.ReevaluateAsync(provider.Id);
        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Once);

        // Giải phóng: giảm allocation → promisedUnused < realFree
        alloc.GrantedBytes = 10 * gb; // promisedUnused=10GB < realFree=90GB
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id);

        // Lần 2 gửi Recovered
        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        var notices = await db.QuotaLockNotices
            .Where(n => n.Reason == LockNoticeReason.ProviderShort)
            .ToListAsync();
        notices.Should().BeEmpty();
    }

    [Fact]
    public async Task ReportFull_Twice_NotifiesOnce()
    {
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 99 * gb); // chỉ còn 1GB
        var admin = MakeSystemAdmin();

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        await db.SaveChangesAsync();

        await monitor.ReportFullAsync(provider.Id);
        await monitor.ReportFullAsync(provider.Id); // lần 2 → đã có notice, không gửi

        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Reevaluate_FullEndsOnlyAtOneGiBFree()
    {
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var providerId = Guid.NewGuid();
        // realFree = 1GiB - 1 byte: không đủ ngưỡng
        var provider = new StorageProvider
        {
            Id = providerId,
            Name = "P",
            TotalCapacityBytes = 10 * gb,
            UsedCapacityBytes = 10 * gb - (ProviderCapacity.FullRecoveryThresholdBytes - 1),
            ExternalUsedBytes = 0,
            HeadroomPercent = 0, // isolate Full check; HeadroomLow không can thiệp
            IsActive = true
        };
        var admin = MakeSystemAdmin();

        // Đặt sẵn notice ProviderFull
        var fullNotice = new QuotaLockNotice
        {
            Id = Guid.NewGuid(),
            TenantId = null,
            SubjectKind = LockSubjectKind.StorageProvider,
            SubjectId = providerId,
            Reason = LockNoticeReason.ProviderFull
        };

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaLockNotices.Add(fullNotice);
        await db.SaveChangesAsync();

        // realFree = 1GiB - 1 → vẫn giữ notice, không gửi Recovered
        await monitor.ReevaluateAsync(providerId);

        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<NotificationType>(), It.IsAny<CancellationToken>()),
            Times.Never);

        (await db.QuotaLockNotices.CountAsync(n => n.Reason == LockNoticeReason.ProviderFull)).Should().Be(1);

        // Bây giờ tăng dung lượng lên đúng 1GiB
        provider.UsedCapacityBytes = 10 * gb - ProviderCapacity.FullRecoveryThresholdBytes;
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(providerId);

        // Giờ mới gửi Recovered
        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Once);

        (await db.QuotaLockNotices.CountAsync(n => n.Reason == LockNoticeReason.ProviderFull)).Should().Be(0);
    }

    [Fact]
    public async Task Reevaluate_RealFreeMinusPromisedBelowHeadroom_NotifiesHeadroomLowOnce()
    {
        // Provider 100 GiB (headroom 10 GiB), Tenant granted 90 GiB used 0, External 5 GiB
        // → realFree 95, promisedUnused 90, dư 5 < 10 → ProviderHeadroomLow
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 0, externalUsed: 5 * gb);
        var admin = MakeSystemAdmin();
        var alloc = MakeTenantAlloc(provider.Id, 90 * gb, 0);

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id);
        await monitor.ReevaluateAsync(provider.Id); // lần 2 → notice đã có, không gửi lại

        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Once);

        var notices = await db.QuotaLockNotices.ToListAsync();
        notices.Should().ContainSingle(n =>
            n.SubjectKind == LockSubjectKind.StorageProvider &&
            n.SubjectId == provider.Id &&
            n.Reason == LockNoticeReason.ProviderHeadroomLow);
        notices.Should().NotContain(n => n.Reason == LockNoticeReason.ProviderShort);
    }

    [Fact]
    public async Task Reevaluate_HeadroomRecovered_RemovesNoticeAndNotifiesRecovered()
    {
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 0, externalUsed: 5 * gb);
        var admin = MakeSystemAdmin();
        var alloc = MakeTenantAlloc(provider.Id, 90 * gb, 0);

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id); // creates HeadroomLow notice

        // Giải phóng: giảm external về 0 → dư = 100 >= 10 → không còn HeadroomLow
        provider.ExternalUsedBytes = 0;
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id);

        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Exactly(2)); // 1 HeadroomLow + 1 Recovered

        (await db.QuotaLockNotices.CountAsync(n => n.Reason == LockNoticeReason.ProviderHeadroomLow)).Should().Be(0);
    }

    [Fact]
    public async Task Reevaluate_OverPromised_OnlyProviderShort()
    {
        // External 15 GiB → realFree 85 < promisedUnused 90 → ProviderShort, không ProviderHeadroomLow
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 0, externalUsed: 15 * gb);
        var admin = MakeSystemAdmin();
        var alloc = MakeTenantAlloc(provider.Id, 90 * gb, 0);

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id);

        var notices = await db.QuotaLockNotices.ToListAsync();
        notices.Should().ContainSingle(n => n.Reason == LockNoticeReason.ProviderShort);
        notices.Should().NotContain(n => n.Reason == LockNoticeReason.ProviderHeadroomLow);
    }

    [Fact]
    public async Task Reevaluate_HeadroomLowToShort_DeletesHeadroomNoticeWithoutRecoveredNotification()
    {
        // Provider chuyển từ HeadroomLow → Short: xóa notice cũ nhưng không gửi "Recovered".
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        // Trạng thái HeadroomLow: external=5GB → realFree=95, promisedUnused=90, dư=5 < headroom=10
        var provider = MakeProvider(100 * gb, 0, externalUsed: 5 * gb);
        var admin = MakeSystemAdmin();
        var alloc = MakeTenantAlloc(provider.Id, 90 * gb, 0);

        db.StorageProviders.Add(provider);
        db.Users.Add(admin);
        db.UserRoles.AddRange(admin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id); // tạo HeadroomLow notice

        // Tình trạng xấu hơn: external tăng → realFree < promisedUnused → Short
        provider.ExternalUsedBytes = 15 * gb; // realFree=85 < promisedUnused=90
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id); // HeadroomLow→Short

        // Chỉ 2 lần notify: HeadroomLow và Short — không có Recovered
        notifierMock.Verify(
            n => n.NotifyAsync(It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
                NotificationType.StorageProviderAlert, It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        // HeadroomLow notice đã bị xóa, Short notice tồn tại
        (await db.QuotaLockNotices.CountAsync(n => n.Reason == LockNoticeReason.ProviderHeadroomLow)).Should().Be(0);
        (await db.QuotaLockNotices.CountAsync(n => n.Reason == LockNoticeReason.ProviderShort)).Should().Be(1);
    }

    [Fact]
    public async Task Notifications_OnlyToActiveSystemAdmins()
    {
        using var db = TestDbContextFactory.Create();
        var notifierMock = new Mock<ISystemNotifier>();
        var monitor = CreateMonitor(db, notifierMock);

        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider(100 * gb, 10 * gb);
        var sharedRole = new Role(SysAdminRoleId, "SystemAdmin", null, null);
        var activeAdmin = MakeSystemAdmin(isActive: true, sharedRole);
        var inactiveAdmin = MakeSystemAdmin(isActive: false, sharedRole);
        var alloc = MakeTenantAlloc(provider.Id, 95 * gb, 0); // isShort=true

        db.StorageProviders.Add(provider);
        db.Users.Add(activeAdmin);
        db.Users.Add(inactiveAdmin);
        db.UserRoles.AddRange(activeAdmin.UserRoles);
        db.UserRoles.AddRange(inactiveAdmin.UserRoles);
        db.QuotaAllocations.Add(alloc);
        await db.SaveChangesAsync();

        await monitor.ReevaluateAsync(provider.Id);

        notifierMock.Verify(
            n => n.NotifyAsync(
                It.Is<IReadOnlyCollection<User>>(r => r.Count == 1 && r.Single().IsActive),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<NotificationType>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
