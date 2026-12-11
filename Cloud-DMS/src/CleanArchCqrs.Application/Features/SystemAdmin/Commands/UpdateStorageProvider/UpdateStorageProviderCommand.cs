using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Helpers;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProvider;

public record UpdateStorageProviderCommand(
    Guid Id,
    string? Name,
    string? ConfigJson
) : IRequest<StorageProviderDto?>;

public class UpdateStorageProviderCommandHandler : IRequestHandler<UpdateStorageProviderCommand, StorageProviderDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IAesEncryptionService _encryptionService;

    public UpdateStorageProviderCommandHandler(
        IApplicationDbContext context,
        IStorageServiceFactory storageServiceFactory,
        IAesEncryptionService encryptionService)
    {
        _context = context;
        _storageServiceFactory = storageServiceFactory;
        _encryptionService = encryptionService;
    }

    public async Task<StorageProviderDto?> Handle(UpdateStorageProviderCommand request, CancellationToken cancellationToken)
    {
        var provider = await _context.StorageProviders
            .FirstOrDefaultAsync(sp => sp.Id == request.Id, cancellationToken);

        if (provider == null)
            return null;

        // Credentials are optional for name-only updates. Validate before changing tracked state.
        if (!string.IsNullOrWhiteSpace(request.ConfigJson))
        {
            if (provider.Type == StorageProviderType.OneDrive
                && OneDriveRawConfigGuard.ContainsClientCredentials(request.ConfigJson))
            {
                throw new BusinessRuleException(
                    "Không thể dán client_id/client_secret của OneDrive qua Cập nhật Token. " +
                    "Vui lòng dùng 'Kết nối lại' để xoay refresh token mà không ghi đè secret trung tâm.");
            }

            var adapter = _storageServiceFactory.CreateServiceFromRawConfig(provider.Type, request.ConfigJson);
            using var adapterLease = adapter as IDisposable;
            var quota = await adapter.GetProviderQuotaAsync(cancellationToken);
            var encryptedConfig = _encryptionService.Encrypt(request.ConfigJson);

            provider.ConfigEncrypted = encryptedConfig;
            provider.TotalCapacityBytes = quota.TotalCapacityBytes;
            provider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, provider.UsedCapacityBytes);
            provider.AccountEmail = quota.AccountEmail ?? provider.AccountEmail;
            provider.Status = "Connected";
            provider.IsActive = true;
            provider.LastSyncAt = DateTime.UtcNow;
        }

        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            provider.Name = request.Name.Trim();
        }

        await _context.SaveChangesAsync(cancellationToken);

        return new StorageProviderDto
        {
            Id = provider.Id,
            Name = provider.Name,
            Type = provider.Type,
            TotalCapacityBytes = provider.TotalCapacityBytes,
            UsedCapacityBytes = provider.UsedCapacityBytes,
            AllocatedToTenantsBytes = 0,
            RootFolderId = provider.RootFolderId,
            AccountEmail = provider.AccountEmail,
            IsActive = provider.IsActive,
            Status = provider.Status,
            CreatedAt = provider.CreatedAt,
            LastSyncAt = provider.LastSyncAt,
            TenantsCount = 0
        };
    }
}
