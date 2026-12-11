using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public class StorageServiceFactory : IStorageServiceFactory
{
    private readonly IAesEncryptionService _encryptionService;
    private readonly string _localBasePath;
    private readonly ILogger<OneDriveStorageService> _oneDriveLogger;
    private readonly OneDriveOAuthSettings _oneDriveOAuthSettings;
    private readonly IStorageProviderTokenStore _tokenStore;

    public StorageServiceFactory(
        IAesEncryptionService encryptionService,
        IConfiguration configuration,
        ILogger<OneDriveStorageService> oneDriveLogger,
        IStorageProviderTokenStore tokenStore)
    {
        _encryptionService = encryptionService;
        _localBasePath = configuration["Storage:LocalBasePath"]
                         ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data", "Storage");
        _oneDriveLogger = oneDriveLogger;
        _oneDriveOAuthSettings = OneDriveOAuthSettings.From(configuration);
        _tokenStore = tokenStore;
    }

    public IStorageService CreateService(StorageProvider provider)
    {
        if (provider.Type == StorageProviderType.Local)
        {
            return CreateServiceFromRawConfig(provider.Type, string.Empty);
        }

        var rawConfigJson = _encryptionService.Decrypt(provider.ConfigEncrypted);
        if (provider.Type == StorageProviderType.OneDrive)
        {
            var providerId = provider.Id;
            return new OneDriveStorageService(rawConfigJson, _oneDriveOAuthSettings, _oneDriveLogger,
                onRefreshTokenRotated: (rt, ct) => _tokenStore.SaveRefreshTokenAsync(providerId, rt, ct));
        }
        return CreateServiceFromRawConfig(provider.Type, rawConfigJson);
    }

    public IStorageService CreateOneDriveServiceForVerification(string rawConfigJson,
        Func<string, CancellationToken, Task> onRefreshTokenRotated)
    {
        return new OneDriveStorageService(rawConfigJson, _oneDriveOAuthSettings, _oneDriveLogger,
            onRefreshTokenRotated: onRefreshTokenRotated);
    }

    public IStorageService CreateServiceFromRawConfig(StorageProviderType type, string rawConfigJson)
    {
        return type switch
        {
            StorageProviderType.GoogleDrive => new GoogleDriveStorageService(rawConfigJson),
            StorageProviderType.OneDrive => new OneDriveStorageService(rawConfigJson, _oneDriveLogger),
            StorageProviderType.Local => new LocalStorageService(_localBasePath),
            StorageProviderType.S3 => new S3StorageService(rawConfigJson),
            _ => throw new NotSupportedException($"Storage Provider Type {type} is not supported.")
        };
    }
}
