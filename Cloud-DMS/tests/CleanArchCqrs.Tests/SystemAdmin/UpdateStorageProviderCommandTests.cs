using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProvider;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class UpdateStorageProviderCommandTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task RenameWithoutCredentials_PreservesConnectionAndCapacity(string? config)
    {
        using var db = TestDbContextFactory.Create();
        var provider = Provider(); db.StorageProviders.Add(provider); db.SaveChanges();
        var originalSync = provider.LastSyncAt;
        var factory = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var encryption = new Mock<IAesEncryptionService>(MockBehavior.Strict);
        var handler = new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object);

        var result = await handler.Handle(new(provider.Id, " Renamed ", config), default);

        result!.Name.Should().Be("Renamed");
        db.ChangeTracker.Clear();
        var saved = await db.StorageProviders.SingleAsync(p => p.Id == provider.Id);
        saved.ConfigEncrypted.Should().Be("existing-encrypted");
        saved.TotalCapacityBytes.Should().Be(100);
        saved.ExternalUsedBytes.Should().Be(5);
        saved.UsedCapacityBytes.Should().Be(20);
        saved.LastSyncAt.Should().Be(originalSync);
        saved.Status.Should().Be("Offline"); saved.IsActive.Should().BeFalse();
        factory.VerifyNoOtherCalls(); encryption.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CredentialsUpdate_ValidatesEncryptsRefreshesAndDisposesAdapter()
    {
        using var db = TestDbContextFactory.Create();
        var provider = Provider(); db.StorageProviders.Add(provider); db.SaveChanges();
        var factory = new Mock<IStorageServiceFactory>();
        var encryption = new Mock<IAesEncryptionService>();
        var adapter = new Mock<IStorageService>(); var disposable = adapter.As<IDisposable>();
        factory.Setup(f => f.CreateServiceFromRawConfig(provider.Type, "test-config")).Returns(adapter.Object);
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new StorageQuotaDto(200, 70, 130));
        encryption.Setup(e => e.Encrypt("test-config")).Returns("new-encrypted");

        var result = await new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object)
            .Handle(new(provider.Id, null, "test-config"), default);

        result!.Name.Should().Be("Original"); provider.ConfigEncrypted.Should().Be("new-encrypted");
        provider.TotalCapacityBytes.Should().Be(200); provider.ExternalUsedBytes.Should().Be(50);
        provider.UsedCapacityBytes.Should().Be(20); provider.RootFolderId.Should().Be("root");
        provider.Status.Should().Be("Connected"); provider.IsActive.Should().BeTrue();
        disposable.Verify(d => d.Dispose(), Times.Once);
        encryption.Verify(e => e.Encrypt("test-config"), Times.Once);
    }

    [Fact]
    public async Task ConnectionFailure_DoesNotChangeProviderAndDisposesAdapter()
    {
        using var db = TestDbContextFactory.Create();
        var provider = Provider(); db.StorageProviders.Add(provider); db.SaveChanges();
        var factory = new Mock<IStorageServiceFactory>();
        var encryption = new Mock<IAesEncryptionService>(MockBehavior.Strict);
        var adapter = new Mock<IStorageService>(); var disposable = adapter.As<IDisposable>();
        factory.Setup(f => f.CreateServiceFromRawConfig(provider.Type, "test-config")).Returns(adapter.Object);
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("connection failed"));
        var handler = new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object);

        var action = () => handler.Handle(new(provider.Id, "Renamed", "test-config"), default);
        await action.Should().ThrowAsync<InvalidOperationException>();

        provider.Name.Should().Be("Original"); provider.ConfigEncrypted.Should().Be("existing-encrypted");
        provider.TotalCapacityBytes.Should().Be(100); provider.IsActive.Should().BeFalse();
        disposable.Verify(d => d.Dispose(), Times.Once); encryption.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdateStorageProvider_Name_Only_Does_Not_Reactivate_Locked_Provider()
    {
        using var db = TestDbContextFactory.Create();
        var provider = Provider(); // IsActive=false, Status="Offline" (vd: bị worker khoá do reauth)
        db.StorageProviders.Add(provider); db.SaveChanges();
        var factory = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var encryption = new Mock<IAesEncryptionService>(MockBehavior.Strict);
        var handler = new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object);

        var result = await handler.Handle(new(provider.Id, "Ten moi", null), default);

        result!.IsActive.Should().BeFalse();
        result.Status.Should().Be("Offline");
        db.ChangeTracker.Clear();
        var saved = await db.StorageProviders.SingleAsync(p => p.Id == provider.Id);
        saved.IsActive.Should().BeFalse();
        saved.Status.Should().Be("Offline");
        factory.VerifyNoOtherCalls(); encryption.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OneDrive_With_ClientSecret_In_Json_Is_Rejected_Not_Silently_Stripped()
    {
        using var db = TestDbContextFactory.Create();
        var provider = Provider();
        provider.Type = StorageProviderType.OneDrive;
        db.StorageProviders.Add(provider); db.SaveChanges();
        var factory = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var encryption = new Mock<IAesEncryptionService>(MockBehavior.Strict);
        var handler = new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object);

        var action = () => handler.Handle(new(provider.Id, null,
            """{"client_id":"attacker","client_secret":"attacker-secret","refresh_token":"rt"}"""), default);

        await action.Should().ThrowAsync<BusinessRuleException>();
        db.ChangeTracker.Clear();
        var saved = await db.StorageProviders.SingleAsync(p => p.Id == provider.Id);
        saved.ConfigEncrypted.Should().Be("existing-encrypted", "khong duoc ghi de config khi bi reject");
        factory.VerifyNoOtherCalls(); encryption.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NonOneDrive_With_CredentialsJson_Still_Works_Unchanged()
    {
        // Regression: GoogleDrive (va cac provider khac) khong bi guard OneDrive chan.
        using var db = TestDbContextFactory.Create();
        var provider = Provider(); db.StorageProviders.Add(provider); db.SaveChanges();
        var factory = new Mock<IStorageServiceFactory>();
        var encryption = new Mock<IAesEncryptionService>();
        var adapter = new Mock<IStorageService>(); var disposable = adapter.As<IDisposable>();
        var json = """{"client_id":"cid","client_secret":"secret"}""";
        factory.Setup(f => f.CreateServiceFromRawConfig(provider.Type, json)).Returns(adapter.Object);
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new StorageQuotaDto(200, 70, 130));
        encryption.Setup(e => e.Encrypt(json)).Returns("new-encrypted");

        var result = await new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object)
            .Handle(new(provider.Id, null, json), default);

        result!.Status.Should().Be("Connected");
        disposable.Verify(d => d.Dispose(), Times.Once);
    }

    [Fact]
    public async Task UnknownProvider_ReturnsNullWithoutCallingStorage()
    {
        using var db = TestDbContextFactory.Create();
        var factory = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var encryption = new Mock<IAesEncryptionService>(MockBehavior.Strict);
        var result = await new UpdateStorageProviderCommandHandler(db, factory.Object, encryption.Object)
            .Handle(new(Guid.NewGuid(), "Name", null), default);
        result.Should().BeNull(); factory.VerifyNoOtherCalls(); encryption.VerifyNoOtherCalls();
    }

    private static StorageProvider Provider() => new()
    {
        Id = Guid.NewGuid(), Name = "Original", Type = StorageProviderType.GoogleDrive,
        ConfigEncrypted = "existing-encrypted", TotalCapacityBytes = 100, UsedCapacityBytes = 20,
        ExternalUsedBytes = 5, RootFolderId = "root", IsActive = false, Status = "Offline",
        LastSyncAt = DateTime.UtcNow.AddDays(-1)
    };
}
