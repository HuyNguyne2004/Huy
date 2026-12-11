using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Enums;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProviderHeadroom;

public record UpdateStorageProviderHeadroomCommand(
    Guid ProviderId,
    int? HeadroomPercent,
    long? HeadroomCapBytes
) : IRequest<StorageProviderHeadroomDto?>;

public record StorageProviderHeadroomDto(
    Guid ProviderId,
    int? HeadroomPercent,
    long? HeadroomCapBytes,
    long HeadroomBytes,
    long AvailableToGrantBytes
);

public class UpdateStorageProviderHeadroomCommandValidator : AbstractValidator<UpdateStorageProviderHeadroomCommand>
{
    public UpdateStorageProviderHeadroomCommandValidator()
    {
        When(c => c.HeadroomPercent.HasValue, () =>
            RuleFor(c => c.HeadroomPercent!.Value)
                .InclusiveBetween(0, 100)
                .WithMessage("Tỉ lệ khoảng chừa phải từ 0 đến 100."));

        When(c => c.HeadroomCapBytes.HasValue, () =>
            RuleFor(c => c.HeadroomCapBytes!.Value)
                .GreaterThanOrEqualTo(0)
                .WithMessage("Trần khoảng chừa không được là số âm."));
    }
}

public class UpdateStorageProviderHeadroomCommandHandler
    : IRequestHandler<UpdateStorageProviderHeadroomCommand, StorageProviderHeadroomDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IStorageProviderAlertMonitor? _alertMonitor;
    private readonly ILogger<UpdateStorageProviderHeadroomCommandHandler> _logger;

    public UpdateStorageProviderHeadroomCommandHandler(
        IApplicationDbContext context,
        IStorageProviderAlertMonitor? alertMonitor = null,
        ILogger<UpdateStorageProviderHeadroomCommandHandler>? logger = null)
    {
        _context = context;
        _alertMonitor = alertMonitor;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<UpdateStorageProviderHeadroomCommandHandler>.Instance;
    }

    public async Task<StorageProviderHeadroomDto?> Handle(
        UpdateStorageProviderHeadroomCommand request,
        CancellationToken cancellationToken)
    {
        var provider = await _context.StorageProviders
            .FirstOrDefaultAsync(sp => sp.Id == request.ProviderId, cancellationToken);

        if (provider == null)
            return null;

        provider.HeadroomPercent = request.HeadroomPercent;
        provider.HeadroomCapBytes = request.HeadroomCapBytes;

        await _context.SaveChangesAsync(cancellationToken);

        // Best-effort alert reevaluation
        try
        {
            if (_alertMonitor != null)
                await _alertMonitor.ReevaluateAsync(request.ProviderId, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ReevaluateAsync sau UpdateHeadroom thất bại cho provider {ProviderId}.", request.ProviderId);
        }

        var grantedToTenants = await _context.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == request.ProviderId)
            .SumAsync(a => a.GrantedBytes, cancellationToken);

        return new StorageProviderHeadroomDto(
            ProviderId: provider.Id,
            HeadroomPercent: provider.HeadroomPercent,
            HeadroomCapBytes: provider.HeadroomCapBytes,
            HeadroomBytes: ProviderCapacity.HeadroomBytes(provider),
            AvailableToGrantBytes: ProviderCapacity.AvailableForGrant(provider, grantedToTenants)
        );
    }
}
