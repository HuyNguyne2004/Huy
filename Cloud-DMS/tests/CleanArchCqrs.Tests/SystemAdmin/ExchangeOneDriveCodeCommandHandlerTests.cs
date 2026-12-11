using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.API.Controllers.Admin;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeOneDriveCode;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public sealed class ExchangeOneDriveCodeCommandHandlerTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses;
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> RequestBodies { get; } = new();

        public StubHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
        {
            _responses = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>(responses);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            RequestBodies.Add(request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            var factory = _responses.Count > 0 ? _responses.Dequeue() : _responses.Last();
            return factory(request);
        }
    }

    private static HttpResponseMessage TokenOk(string refreshToken = "rt-1") => new(HttpStatusCode.OK)
    {
        Content = new StringContent($"{{\"access_token\":\"at-1\",\"refresh_token\":\"{refreshToken}\"}}", Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage TokenInvalidGrant() => new(HttpStatusCode.BadRequest)
    {
        Content = new StringContent("{\"error\":\"invalid_grant\"}", Encoding.UTF8, "application/json")
    };

    private static IConfiguration Configured() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OneDriveOAuth:ClientId"] = "app-client-id",
            ["OneDriveOAuth:ClientSecret"] = "app-client-secret"
        })
        .Build();

    private static IConfiguration NotConfigured() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>())
        .Build();

    private static (Mock<IStorageServiceFactory> factory, Mock<IStorageService> adapter) MockAdapter(string? email = "a@outlook.com", string? rootFolderId = "new-root")
    {
        var factory = new Mock<IStorageServiceFactory>();
        var adapter = new Mock<IStorageService>();
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(1000, 100, 900, email));
        adapter.Setup(a => a.CreateFolderAsync("CloudDMS_Root", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rootFolderId!);
        factory.Setup(f => f.CreateServiceFromRawConfig(StorageProviderType.OneDrive, It.IsAny<string>())).Returns(adapter.Object);
        factory.Setup(f => f.CreateOneDriveServiceForVerification(It.IsAny<string>(),
            It.IsAny<Func<string, CancellationToken, Task>>())).Returns(adapter.Object);
        return (factory, adapter);
    }

    private static Mock<IAesEncryptionService> SimpleEncryption() => Encryption();

    private static Mock<IAesEncryptionService> Encryption()
    {
        var encryption = new Mock<IAesEncryptionService>();
        encryption.Setup(e => e.Encrypt(It.IsAny<string>())).Returns<string>(s => "enc:" + s);
        encryption.Setup(e => e.Decrypt(It.IsAny<string>())).Returns<string>(s => s.Substring(4));
        return encryption;
    }

    [Fact]
    public async Task New_Account_Creates_Provider_With_Email_Name_And_Root_Folder()
    {
        using var db = TestDbContextFactory.Create();
        var (factory, _) = MockAdapter(email: "a@outlook.com", rootFolderId: "root-1");
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk()));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handler.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier"), default);

        result.Success.Should().BeTrue();
        result.AccountEmail.Should().Be("a@outlook.com");
        var saved = await db.StorageProviders.SingleAsync();
        saved.Name.Should().Be("Microsoft OneDrive (a@outlook.com)");
        saved.RootFolderId.Should().Be("root-1");
        saved.Status.Should().Be(StorageProviderStatus.Connected);
        var decrypted = encryption.Object.Decrypt(saved.ConfigEncrypted);
        decrypted.Should().Contain("refresh_token");
        decrypted.Should().NotContain("client_secret");
    }

    [Fact]
    public async Task Same_Email_Different_Case_Updates_Existing_Provider()
    {
        using var db = TestDbContextFactory.Create();
        var existing = new StorageProvider("Microsoft OneDrive (a@outlook.com)", StorageProviderType.OneDrive, "enc:old", 1, 0, "root-existing")
        {
            AccountEmail = "a@outlook.com",
            IsActive = true,
            Status = StorageProviderStatus.Connected
        };
        db.StorageProviders.Add(existing);
        db.SaveChanges();

        var (factory, adapter) = MockAdapter(email: "A@OUTLOOK.com");
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk()));
        var handlerUnderTest = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handlerUnderTest.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier"), default);

        result.Success.Should().BeTrue();
        db.StorageProviders.Count().Should().Be(1);
        var saved = await db.StorageProviders.SingleAsync();
        saved.Id.Should().Be(existing.Id);
        saved.RootFolderId.Should().Be("root-existing");
        adapter.Verify(a => a.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Missing_Email_Rejects_Without_Creating_Provider()
    {
        using var db = TestDbContextFactory.Create();
        var (factory, _) = MockAdapter(email: null);
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk()));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handler.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier"), default);

        result.Success.Should().BeFalse();
        db.StorageProviders.Count().Should().Be(0);
    }

    [Fact]
    public async Task Not_Configured_Returns_Failure_Without_Calling_Microsoft()
    {
        using var db = TestDbContextFactory.Create();
        var (factory, _) = MockAdapter();
        var encryption = Encryption();
        var stub = new StubHandler(_ => TokenOk());
        var http = new HttpClient(stub);
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, NotConfigured(), http);

        var result = await handler.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier"), default);

        result.Success.Should().BeFalse();
        stub.Requests.Should().BeEmpty();
        factory.Verify(f => f.CreateServiceFromRawConfig(It.IsAny<StorageProviderType>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Token_Request_Sends_CodeVerifier_And_Uses_Consumers_Endpoint()
    {
        using var db = TestDbContextFactory.Create();
        var (factory, _) = MockAdapter();
        var encryption = Encryption();
        var stub = new StubHandler(_ => TokenOk());
        var http = new HttpClient(stub);
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        await handler.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "my-verifier"), default);

        stub.Requests.Single().RequestUri!.ToString().Should().Be("https://login.microsoftonline.com/consumers/oauth2/v2.0/token");
        stub.RequestBodies.Single().Should().Contain("code_verifier=my-verifier");
    }

    [Fact]
    public async Task Reconnect_With_Matching_Email_Replaces_Token_Keeps_Id_RootFolder_And_Reactivates()
    {
        using var db = TestDbContextFactory.Create();
        var existing = new StorageProvider("Microsoft OneDrive (a@outlook.com)", StorageProviderType.OneDrive, "enc:old", 1, 0, "root-existing")
        {
            AccountEmail = "a@outlook.com",
            IsActive = false,
            Status = StorageProviderStatus.ReconnectRequired
        };
        db.StorageProviders.Add(existing);
        db.SaveChanges();

        var (factory, adapter) = MockAdapter(email: "a@outlook.com");
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk("rt-new")));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handler.Handle(
            new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier", ReconnectProviderId: existing.Id), default);

        result.Success.Should().BeTrue();
        var saved = await db.StorageProviders.SingleAsync();
        saved.Id.Should().Be(existing.Id);
        saved.RootFolderId.Should().Be("root-existing");
        saved.IsActive.Should().BeTrue();
        saved.Status.Should().Be(StorageProviderStatus.Connected);
        adapter.Verify(a => a.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Reconnect_With_Different_Email_Is_Rejected_And_Changes_Nothing()
    {
        using var db = TestDbContextFactory.Create();
        var existing = new StorageProvider("Microsoft OneDrive (a@outlook.com)", StorageProviderType.OneDrive, "enc:old", 1, 0, "root-existing")
        {
            AccountEmail = "a@outlook.com",
            IsActive = true,
            Status = StorageProviderStatus.Connected
        };
        db.StorageProviders.Add(existing);
        db.SaveChanges();

        var (factory, _) = MockAdapter(email: "b@outlook.com");
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk()));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handler.Handle(
            new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier", ReconnectProviderId: existing.Id), default);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("a@outlook.com");
        result.Message.Should().Contain("b@outlook.com");
        db.StorageProviders.Count().Should().Be(1);
        var saved = await db.StorageProviders.SingleAsync();
        saved.ConfigEncrypted.Should().Be("enc:old");
        saved.AccountEmail.Should().Be("a@outlook.com");
    }

    [Fact]
    public async Task Failed_Exchange_Does_Not_Modify_Existing_Provider()
    {
        using var db = TestDbContextFactory.Create();
        var (factory, _) = MockAdapter();
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk(), _ => TokenInvalidGrant()));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var first = await handler.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier"), default);
        first.Success.Should().BeTrue();
        var providerId = (await db.StorageProviders.SingleAsync()).Id;
        var configBefore = (await db.StorageProviders.SingleAsync()).ConfigEncrypted;

        var second = await handler.Handle(new ExchangeOneDriveCodeCommand("code2", "https://redirect", "verifier"), default);

        second.Success.Should().BeFalse();
        db.StorageProviders.Count().Should().Be(1);
        var saved = await db.StorageProviders.SingleAsync();
        saved.Id.Should().Be(providerId);
        saved.ConfigEncrypted.Should().Be(configBefore);
    }

    [Fact]
    public async Task Rotated_Refresh_Token_During_Verify_Is_Saved_Instead_Of_Original()
    {
        // IMPORTANT #2: RT0 (tu doi code) co the bi xoay vong thanh RT1 ngay trong lan verify
        // (GetProviderQuotaAsync) — phai luu RT1, khong luu lai RT0 da tieu.
        using var db = TestDbContextFactory.Create();
        var factory = new Mock<IStorageServiceFactory>();
        var adapter = new Mock<IStorageService>();
        adapter.Setup(a => a.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(1000, 100, 900, "a@outlook.com"));
        adapter.Setup(a => a.CreateFolderAsync("CloudDMS_Root", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync("root-1");
        factory.Setup(f => f.CreateOneDriveServiceForVerification(It.IsAny<string>(),
                It.IsAny<Func<string, CancellationToken, Task>>()))
            .Returns((string _, Func<string, CancellationToken, Task> onRotated) =>
            {
                // simulate OneDriveRefreshTokenCredential xoay vong ngay trong lan verify nay
                onRotated("rt-rotated", CancellationToken.None).GetAwaiter().GetResult();
                return adapter.Object;
            });
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk("rt-original")));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handler.Handle(new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier"), default);

        result.Success.Should().BeTrue();
        var saved = await db.StorageProviders.SingleAsync();
        var decrypted = encryption.Object.Decrypt(saved.ConfigEncrypted);
        decrypted.Should().Contain("rt-rotated");
        decrypted.Should().NotContain("rt-original");
    }

    [Fact]
    public async Task Reconnect_With_NonOneDrive_ProviderId_Is_Rejected()
    {
        // IMPORTANT #3: ReconnectProviderId tro vao mot provider khac loai (vd GoogleDrive) khong duoc
        // phep bi ghi de boi JSON OneDrive.
        using var db = TestDbContextFactory.Create();
        var googleProvider = new StorageProvider("Google Drive", StorageProviderType.GoogleDrive, "enc:old", 1, 0, "root-g")
        {
            AccountEmail = "a@outlook.com",
            IsActive = true,
            Status = "Connected"
        };
        db.StorageProviders.Add(googleProvider);
        db.SaveChanges();

        var (factory, _) = MockAdapter(email: "a@outlook.com");
        var encryption = Encryption();
        var http = new HttpClient(new StubHandler(_ => TokenOk()));
        var handler = new ExchangeOneDriveCodeCommandHandler(factory.Object, db, encryption.Object, Configured(), http);

        var result = await handler.Handle(
            new ExchangeOneDriveCodeCommand("code", "https://redirect", "verifier", ReconnectProviderId: googleProvider.Id), default);

        result.Success.Should().BeFalse();
        db.ChangeTracker.Clear();
        var saved = await db.StorageProviders.SingleAsync(p => p.Id == googleProvider.Id);
        saved.ConfigEncrypted.Should().Be("enc:old", "khong duoc ghi de config cua provider sai loai");
        saved.Type.Should().Be(StorageProviderType.GoogleDrive);
    }

    [Fact]
    public void OAuthConfig_Never_Returns_ClientSecret()
    {
        var controller = new StorageProvidersController();
        var config = Configured();

        var actionResult = controller.GetOneDriveOAuthConfig(config);

        var okResult = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(actionResult);
        var json = JsonSerializer.Serialize(okResult.Value);
        json.Should().NotContain("app-client-secret");
        json.Should().Contain("app-client-id");
    }
}
