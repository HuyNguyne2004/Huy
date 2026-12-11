using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ConnectStorageProvider;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

/// <summary>
/// Critical fix review: ConnectStorageProviderCommand khong duoc phep nhan client_id/client_secret
/// cua OneDrive qua JSON dan tu trinh duyet (R5/R12) — phai dung luong OAuth/Ket noi lai.
/// </summary>
public sealed class ConnectStorageProviderCommandOneDriveGuardTests
{
    [Fact]
    public async Task OneDrive_With_ClientCredentials_In_Json_Is_Rejected()
    {
        using var db = TestDbContextFactory.Create();
        var factory = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var encryption = new Mock<IAesEncryptionService>(MockBehavior.Strict);
        var handler = new ConnectStorageProviderCommandHandler(db, factory.Object, encryption.Object);

        var action = () => handler.Handle(new ConnectStorageProviderCommand(
            "My OneDrive", StorageProviderType.OneDrive,
            """{"client_id":"attacker","client_secret":"attacker-secret","refresh_token":"rt"}"""), default);

        await action.Should().ThrowAsync<BusinessRuleException>();
        db.StorageProviders.Should().BeEmpty();
        factory.VerifyNoOtherCalls(); encryption.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NonOneDrive_With_CredentialsJson_Still_Works_Unchanged()
    {
        using var db = TestDbContextFactory.Create();
        var factory = new Mock<IStorageServiceFactory>();
        var encryption = new Mock<IAesEncryptionService>();
        var adapter = new Mock<IStorageService>();
        var json = """{"client_id":"cid","client_secret":"secret"}""";
        factory.Setup(f => f.CreateServiceFromRawConfig(StorageProviderType.GoogleDrive, json)).Returns(adapter.Object);
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(200, 0, 200));
        adapter.Setup(a => a.CreateFolderAsync("CloudDMS_Root", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync("root-1");
        encryption.Setup(e => e.Encrypt(json)).Returns("enc");

        var result = await new ConnectStorageProviderCommandHandler(db, factory.Object, encryption.Object)
            .Handle(new ConnectStorageProviderCommand("GDrive", StorageProviderType.GoogleDrive, json), default);

        result.Should().NotBeNull();
        db.StorageProviders.Should().HaveCount(1);
    }
}
