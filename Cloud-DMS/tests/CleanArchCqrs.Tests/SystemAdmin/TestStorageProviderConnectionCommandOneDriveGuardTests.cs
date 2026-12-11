using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.TestStorageProviderConnection;
using CleanArchCqrs.Domain.Entities;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

/// <summary>
/// Critical fix review: TestStorageProviderConnectionCommand khong duoc phep test ket noi bang
/// client_id/client_secret OneDrive dan tu trinh duyet (R5/R12).
/// </summary>
public sealed class TestStorageProviderConnectionCommandOneDriveGuardTests
{
    [Fact]
    public async Task OneDrive_With_ClientCredentials_In_Json_Is_Rejected()
    {
        var factory = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var handler = new TestStorageProviderConnectionCommandHandler(factory.Object);

        var result = await handler.Handle(new TestStorageProviderConnectionCommand(
            StorageProviderType.OneDrive,
            """{"client_id":"attacker","client_secret":"attacker-secret","refresh_token":"rt"}"""), default);

        result.Success.Should().BeFalse();
        factory.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NonOneDrive_With_CredentialsJson_Still_Works_Unchanged()
    {
        var factory = new Mock<IStorageServiceFactory>();
        var adapter = new Mock<IStorageService>();
        var json = """{"client_id":"cid","client_secret":"secret"}""";
        factory.Setup(f => f.CreateServiceFromRawConfig(StorageProviderType.GoogleDrive, json)).Returns(adapter.Object);
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(200, 0, 200));
        var handler = new TestStorageProviderConnectionCommandHandler(factory.Object);

        var result = await handler.Handle(new TestStorageProviderConnectionCommand(StorageProviderType.GoogleDrive, json), default);

        result.Success.Should().BeTrue();
    }
}
