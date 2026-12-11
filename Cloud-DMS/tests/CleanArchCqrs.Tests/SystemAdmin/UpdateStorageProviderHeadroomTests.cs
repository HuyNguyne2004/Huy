using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProviderHeadroom;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using FluentValidation.TestHelper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class UpdateStorageProviderHeadroomTests
{
    private const long GiB = 1024L * 1024 * 1024;

    private static StorageProvider MakeProvider(long totalBytes) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "TestProvider",
            TotalCapacityBytes = totalBytes,
            IsActive = true,
            Status = "Connected",
            Type = StorageProviderType.Local
        };

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Update_SetsPolicy_ReturnsEffectiveHeadroomAndAvailable()
    {
        // Provider 100 GiB, granted 0 → set (5, null) → HeadroomBytes = 5 GiB, AvailableToGrantBytes = 95 GiB
        var db = TestDbContextFactory.Create();
        var provider = MakeProvider(100 * GiB);
        db.StorageProviders.Add(provider);
        await db.SaveChangesAsync();

        var alertMonitor = new Mock<IStorageProviderAlertMonitor>();
        var handler = new UpdateStorageProviderHeadroomCommandHandler(
            db, alertMonitor.Object, NullLogger<UpdateStorageProviderHeadroomCommandHandler>.Instance);

        var result = await handler.Handle(
            new UpdateStorageProviderHeadroomCommand(provider.Id, 5, null),
            CancellationToken.None);

        result.Should().NotBeNull();
        result!.HeadroomPercent.Should().Be(5);
        result.HeadroomCapBytes.Should().BeNull();
        result.HeadroomBytes.Should().Be(5 * GiB);
        result.AvailableToGrantBytes.Should().Be(95 * GiB);

        var saved = await db.StorageProviders.FindAsync(provider.Id);
        saved!.HeadroomPercent.Should().Be(5);
        saved.HeadroomCapBytes.Should().BeNull();
    }

    [Fact]
    public async Task Update_NullsRestoreSystemDefault()
    {
        // set (null, null) → HeadroomBytes = min(100GiB * 10/100, 20GiB) = 10 GiB
        var db = TestDbContextFactory.Create();
        var provider = MakeProvider(100 * GiB);
        provider.HeadroomPercent = 50;
        provider.HeadroomCapBytes = 1 * GiB;
        db.StorageProviders.Add(provider);
        await db.SaveChangesAsync();

        var alertMonitor = new Mock<IStorageProviderAlertMonitor>();
        var handler = new UpdateStorageProviderHeadroomCommandHandler(
            db, alertMonitor.Object, NullLogger<UpdateStorageProviderHeadroomCommandHandler>.Instance);

        var result = await handler.Handle(
            new UpdateStorageProviderHeadroomCommand(provider.Id, null, null),
            CancellationToken.None);

        result.Should().NotBeNull();
        result!.HeadroomBytes.Should().Be(10 * GiB); // min(100*10/100, 20GiB) = 10 GiB
    }

    [Fact]
    public async Task Update_BelowAlreadyGranted_DoesNotReduceGrants_AvailableIsZero()
    {
        // Provider 100 GiB, granted 95 GiB, set (10, null) → AvailableToGrantBytes = 0; alert called once
        var db = TestDbContextFactory.Create();
        var provider = MakeProvider(100 * GiB);
        db.StorageProviders.Add(provider);
        db.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = Guid.NewGuid(),
            StorageProviderId = provider.Id,
            GrantedBytes = 95 * GiB
        });
        await db.SaveChangesAsync();

        var alertMonitor = new Mock<IStorageProviderAlertMonitor>();
        var handler = new UpdateStorageProviderHeadroomCommandHandler(
            db, alertMonitor.Object, NullLogger<UpdateStorageProviderHeadroomCommandHandler>.Instance);

        var result = await handler.Handle(
            new UpdateStorageProviderHeadroomCommand(provider.Id, 10, null),
            CancellationToken.None);

        result.Should().NotBeNull();
        result!.AvailableToGrantBytes.Should().Be(0);
        alertMonitor.Verify(m => m.ReevaluateAsync(provider.Id, It.IsAny<CancellationToken>()), Times.Once);

        // Grants unchanged
        var alloc = await db.QuotaAllocations.FirstAsync();
        alloc.GrantedBytes.Should().Be(95 * GiB);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(101, null)]
    [InlineData(null, -1L)]
    public void Validator_RejectsInvalidPolicy(int? percent, long? cap)
    {
        var validator = new UpdateStorageProviderHeadroomCommandValidator();
        var command = new UpdateStorageProviderHeadroomCommand(Guid.NewGuid(), percent, cap);
        var result = validator.TestValidate(command);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Update_UnknownProvider_ReturnsNull()
    {
        var db = TestDbContextFactory.Create();
        var alertMonitor = new Mock<IStorageProviderAlertMonitor>();
        var handler = new UpdateStorageProviderHeadroomCommandHandler(
            db, alertMonitor.Object, NullLogger<UpdateStorageProviderHeadroomCommandHandler>.Instance);

        var result = await handler.Handle(
            new UpdateStorageProviderHeadroomCommand(Guid.NewGuid(), 5, null),
            CancellationToken.None);

        result.Should().BeNull();
    }
}
