using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services.Storage;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CleanArchCqrs.Tests.Services.Storage;

/// <summary>Reversible fake: avoids depending on the real AES implementation's key setup in tests.</summary>
public class FakeAesEncryptionService : IAesEncryptionService
{
    public string Encrypt(string plainText) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plainText));
    public string Decrypt(string cipherText) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cipherText));
}

/// <summary>Scope factory that always hands back a scope resolving to the same underlying InMemory AppDbContext
/// (as IApplicationDbContext), so the test can read back what the store wrote.</summary>
public class SingleContextScopeFactory : IServiceScopeFactory
{
    private readonly ServiceProvider _provider;

    public SingleContextScopeFactory(out AppDbContext context, IAesEncryptionService aes)
    {
        context = TestDbContextFactory.Create();
        var services = new ServiceCollection();
        services.AddSingleton<IApplicationDbContext>(context);
        services.AddSingleton(aes);
        _provider = services.BuildServiceProvider();
    }

    public IServiceScope CreateScope() => new NoopScope(_provider);

    private sealed class NoopScope(ServiceProvider provider) : IServiceScope
    {
        public IServiceProvider ServiceProvider => provider;
        public void Dispose() { }
    }
}

public class StorageProviderTokenStoreTests
{
    [Fact]
    public async Task SaveRefreshToken_Rewrites_Encrypted_Config_Keeping_Other_Fields()
    {
        var aes = new FakeAesEncryptionService();
        var scopeFactory = new SingleContextScopeFactory(out var context, aes);

        var storageProvider = new StorageProvider(
            "OneDrive test", StorageProviderType.OneDrive,
            aes.Encrypt("""{"refresh_token":"T1","tenant_id":"consumers"}"""),
            0, 0, null);
        context.StorageProviders.Add(storageProvider);
        await context.SaveChangesAsync(CancellationToken.None);

        var store = new StorageProviderTokenStore(scopeFactory, aes);
        await store.SaveRefreshTokenAsync(storageProvider.Id, "T2", CancellationToken.None);

        var reloaded = await context.StorageProviders.FindAsync(storageProvider.Id);
        var decrypted = aes.Decrypt(reloaded!.ConfigEncrypted);
        using var doc = System.Text.Json.JsonDocument.Parse(decrypted);
        doc.RootElement.GetProperty("refresh_token").GetString().Should().Be("T2");
        doc.RootElement.GetProperty("tenant_id").GetString().Should().Be("consumers");
    }

    [Fact]
    public async Task SaveRefreshToken_Unknown_Provider_Is_NoOp()
    {
        var aes = new FakeAesEncryptionService();
        var scopeFactory = new SingleContextScopeFactory(out var context, aes);
        var store = new StorageProviderTokenStore(scopeFactory, aes);

        await store.Invoking(s => s.SaveRefreshTokenAsync(Guid.NewGuid(), "T2", CancellationToken.None))
            .Should().NotThrowAsync();
    }

    [Fact]
    public void Settings_From_Config_IsConfigured_False_When_Secret_Missing()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OneDriveOAuth:ClientId"] = "cid"
        }).Build();

        var settings = OneDriveOAuthSettings.From(config);

        settings.ClientId.Should().Be("cid");
        settings.ClientSecret.Should().BeNull();
        settings.IsConfigured.Should().BeFalse();
    }

    [Fact]
    public void Delegated_Config_Without_ClientSecret_Constructs_When_App_Settings_Provided()
    {
        var configJson = """{"client_id":"cid","tenant_id":"consumers","refresh_token":"T1"}""";
        var appSettings = new OneDriveOAuthSettings("cid", "app-secret", null);

        var act = () => new OneDriveStorageService(configJson, appSettings);

        act.Should().NotThrow();
    }
}
