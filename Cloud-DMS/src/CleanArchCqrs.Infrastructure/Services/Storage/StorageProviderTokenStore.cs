using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

/// <summary>
/// Ghi refresh_token xoay vòng trở lại config đã mã hoá của storage provider. Luôn mở một
/// DI scope mới để lấy <see cref="IApplicationDbContext"/> riêng — không dùng chung context của
/// caller (worker/credential có thể đang giữ context khác với entity khác đang theo dõi).
/// </summary>
public class StorageProviderTokenStore : IStorageProviderTokenStore
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAesEncryptionService _encryptionService;

    public StorageProviderTokenStore(IServiceScopeFactory scopeFactory, IAesEncryptionService encryptionService)
    {
        _scopeFactory = scopeFactory;
        _encryptionService = encryptionService;
    }

    public async Task SaveRefreshTokenAsync(Guid providerId, string refreshToken, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

        var provider = await context.StorageProviders.FirstOrDefaultAsync(p => p.Id == providerId, ct);
        if (provider is null)
        {
            return; // Provider không còn tồn tại — bỏ qua, không throw.
        }

        var decrypted = _encryptionService.Decrypt(provider.ConfigEncrypted);
        var node = JsonNode.Parse(decrypted)!.AsObject();
        node["refresh_token"] = refreshToken;

        provider.ConfigEncrypted = _encryptionService.Encrypt(node.ToJsonString());
        await context.SaveChangesAsync(ct);
    }
}
