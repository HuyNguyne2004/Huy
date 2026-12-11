using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

/// <summary>
/// R16: worker chỉ khoá provider OneDrive (IsActive=false, Status=ReconnectRequired) sau 2 lần
/// liên tiếp gặp <see cref="OneDriveReauthRequiredException"/>; không bao giờ khoá với lỗi tạm
/// thời/không xác định/cấu hình ứng dụng; đếm bị reset bởi một lần thành công; cảnh báo lỗi cấu
/// hình ứng dụng giới hạn 1 lần/24h.
/// </summary>
public class StorageCapacitySyncWorkerOneDriveTests
{
    private static StorageProvider MakeProvider(string name = "OD1", bool isActive = true) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Type = StorageProviderType.OneDrive,
        TotalCapacityBytes = 100L * 1024 * 1024 * 1024,
        UsedCapacityBytes = 0,
        IsActive = isActive
    };

    private static (StorageCapacitySyncWorker worker, Mock<IStorageServiceFactory> factoryMock, Mock<IStorageProviderAlertMonitor> monitorMock)
        CreateWorker(Infrastructure.Persistence.AppDbContext db)
    {
        var factoryMock = new Mock<IStorageServiceFactory>();
        var monitorMock = new Mock<IStorageProviderAlertMonitor>();

        var scopeFactory = new Mock<IServiceScopeFactory>();
        var scope = new Mock<IServiceScope>();
        var provider = new Mock<IServiceProvider>();

        provider.Setup(p => p.GetService(typeof(Infrastructure.Persistence.AppDbContext))).Returns(db);
        provider.Setup(p => p.GetService(typeof(IStorageServiceFactory))).Returns(factoryMock.Object);
        provider.Setup(p => p.GetService(typeof(IStorageProviderAlertMonitor))).Returns(monitorMock.Object);

        scope.Setup(s => s.ServiceProvider).Returns(provider.Object);
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        var worker = new StorageCapacitySyncWorker(scopeFactory.Object, NullLogger<StorageCapacitySyncWorker>.Instance);
        return (worker, factoryMock, monitorMock);
    }

    private static void SetupThrow(Mock<IStorageServiceFactory> factoryMock, StorageProvider provider, Exception ex)
    {
        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ThrowsAsync(ex);
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == provider.Id))).Returns(storageMock.Object);
    }

    private static void SetupSuccess(Mock<IStorageServiceFactory> factoryMock, StorageProvider provider)
    {
        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(100L * 1024 * 1024 * 1024, 1024, 100L * 1024 * 1024 * 1024 - 1024));
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == provider.Id))).Returns(storageMock.Object);
    }

    [Fact]
    public async Task Reauth_Once_Does_Not_Lock_Provider()
    {
        using var db = TestDbContextFactory.Create();
        var p = MakeProvider();
        db.StorageProviders.Add(p);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);
        SetupThrow(factoryMock, p, new OneDriveReauthRequiredException("expired"));

        await worker.ProcessAsync(CancellationToken.None);

        var reloaded = await db.StorageProviders.FirstAsync(x => x.Id == p.Id);
        reloaded.IsActive.Should().BeTrue();
        reloaded.Status.Should().NotBe(StorageProviderStatus.ReconnectRequired);
        monitorMock.Verify(m => m.NotifyOneDriveAuthIssueAsync(It.IsAny<Guid?>(), It.IsAny<OneDriveAuthIssue>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Reauth_Twice_Locks_Provider()
    {
        using var db = TestDbContextFactory.Create();
        var p = MakeProvider();
        db.StorageProviders.Add(p);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);
        SetupThrow(factoryMock, p, new OneDriveReauthRequiredException("expired"));

        await worker.ProcessAsync(CancellationToken.None); // lần 1: chưa khoá
        await worker.ProcessAsync(CancellationToken.None); // lần 2: khoá

        var reloaded = await db.StorageProviders.FirstAsync(x => x.Id == p.Id);
        reloaded.IsActive.Should().BeFalse();
        reloaded.Status.Should().Be(StorageProviderStatus.ReconnectRequired);
        monitorMock.Verify(m => m.NotifyOneDriveAuthIssueAsync(p.Id, OneDriveAuthIssue.ReconnectRequired, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Success_Between_Failures_Resets_Counter()
    {
        using var db = TestDbContextFactory.Create();
        var p = MakeProvider();
        db.StorageProviders.Add(p);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);

        SetupThrow(factoryMock, p, new OneDriveReauthRequiredException("expired"));
        await worker.ProcessAsync(CancellationToken.None); // lần 1 lỗi

        SetupSuccess(factoryMock, p);
        await worker.ProcessAsync(CancellationToken.None); // thành công -> reset

        SetupThrow(factoryMock, p, new OneDriveReauthRequiredException("expired"));
        await worker.ProcessAsync(CancellationToken.None); // lần 1 (mới) lỗi -> chưa khoá

        var reloaded = await db.StorageProviders.FirstAsync(x => x.Id == p.Id);
        reloaded.IsActive.Should().BeTrue();
        monitorMock.Verify(m => m.NotifyOneDriveAuthIssueAsync(It.IsAny<Guid?>(), It.IsAny<OneDriveAuthIssue>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AppConfig_Error_Notifies_Once_Per_24h_And_Never_Locks_Providers()
    {
        using var db = TestDbContextFactory.Create();
        var p = MakeProvider();
        db.StorageProviders.Add(p);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);
        SetupThrow(factoryMock, p, new OneDriveAppConfigException("bad client secret"));

        await worker.ProcessAsync(CancellationToken.None);
        await worker.ProcessAsync(CancellationToken.None);
        await worker.ProcessAsync(CancellationToken.None);

        var reloaded = await db.StorageProviders.FirstAsync(x => x.Id == p.Id);
        reloaded.IsActive.Should().BeTrue();
        reloaded.Status.Should().NotBe(StorageProviderStatus.ReconnectRequired);
        monitorMock.Verify(m => m.NotifyOneDriveAuthIssueAsync(p.Id, OneDriveAuthIssue.AppConfigInvalid, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Transient_And_Unknown_Never_Lock_And_Keep_LastSyncAt()
    {
        using var db = TestDbContextFactory.Create();
        var transient = MakeProvider("Transient");
        var unknown = MakeProvider("Unknown");
        db.StorageProviders.AddRange(transient, unknown);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);
        SetupThrow(factoryMock, transient, new OneDriveTransientAuthException(TimeSpan.FromSeconds(30)));
        SetupThrow(factoryMock, unknown, new OneDriveUnknownAuthException(500));

        await worker.ProcessAsync(CancellationToken.None);
        await worker.ProcessAsync(CancellationToken.None);
        await worker.ProcessAsync(CancellationToken.None);

        var reloadedTransient = await db.StorageProviders.FirstAsync(x => x.Id == transient.Id);
        var reloadedUnknown = await db.StorageProviders.FirstAsync(x => x.Id == unknown.Id);
        reloadedTransient.IsActive.Should().BeTrue();
        reloadedTransient.LastSyncAt.Should().BeNull();
        reloadedUnknown.IsActive.Should().BeTrue();
        reloadedUnknown.LastSyncAt.Should().BeNull();
        monitorMock.Verify(m => m.NotifyOneDriveAuthIssueAsync(It.IsAny<Guid?>(), It.IsAny<OneDriveAuthIssue>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Locked_Provider_Is_Skipped_On_Next_Run()
    {
        using var db = TestDbContextFactory.Create();
        var locked = MakeProvider("Locked", isActive: false);
        locked.Status = StorageProviderStatus.ReconnectRequired;
        db.StorageProviders.Add(locked);
        await db.SaveChangesAsync();

        var (worker, factoryMock, _) = CreateWorker(db);

        var count = await worker.ProcessAsync(CancellationToken.None);

        count.Should().Be(0);
        factoryMock.Verify(f => f.CreateService(It.IsAny<StorageProvider>()), Times.Never);
    }

    [Fact]
    public async Task LastSyncAt_Only_Updates_On_Success()
    {
        using var db = TestDbContextFactory.Create();
        var p = MakeProvider();
        db.StorageProviders.Add(p);
        await db.SaveChangesAsync();

        var (worker, factoryMock, _) = CreateWorker(db);
        SetupThrow(factoryMock, p, new OneDriveReauthRequiredException("expired"));
        await worker.ProcessAsync(CancellationToken.None);

        var afterFailure = await db.StorageProviders.FirstAsync(x => x.Id == p.Id);
        afterFailure.LastSyncAt.Should().BeNull();

        SetupSuccess(factoryMock, p);
        await worker.ProcessAsync(CancellationToken.None);

        var afterSuccess = await db.StorageProviders.FirstAsync(x => x.Id == p.Id);
        afterSuccess.LastSyncAt.Should().NotBeNull();
    }
}
