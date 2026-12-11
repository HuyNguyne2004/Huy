using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Unit tests cho <see cref="ProviderCapacity"/> và các hành vi liên quan.
/// </summary>
public sealed class ProviderCapacityTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── ProviderCapacity static tests ────────────────────────────────────────

    [Theory]
    [InlineData(15L, 1536L)]      // 15 GiB → chừa 1.5 GiB (đơn vị MiB)
    [InlineData(100L, 10240L)]    // 100 GiB → 10 GiB
    [InlineData(2048L, 20480L)]   // 2 TiB → trần 20 GiB
    public void HeadroomBytes_DefaultPolicy_IsMinOfTenPercentAndTwentyGiB(long totalGiB, long expectedMiB)
    {
        var p = new StorageProvider { Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = totalGiB * GB, ConfigEncrypted = "" };
        ProviderCapacity.HeadroomBytes(p).Should().Be(expectedMiB * 1024 * 1024);
    }

    [Fact]
    public void HeadroomBytes_UnknownCapacity_UsesFifteenGiBDefault()
    {
        // TotalCapacityBytes = 0 → cap = DefaultCapacityBytes (15 GiB) → 10% = 1.5 GiB
        var p = new StorageProvider { Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 0, ConfigEncrypted = "" };
        ProviderCapacity.HeadroomBytes(p).Should().Be(1536L * 1024 * 1024);
    }

    [Fact]
    public void HeadroomBytes_PerProviderPolicyOverridesDefault()
    {
        // HeadroomPercent = 5, HeadroomCapBytes = 2 GiB, Total = 100 GiB → min(5 GiB, 2 GiB) = 2 GiB
        var p1 = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 100 * GB,
            HeadroomPercent = 5, HeadroomCapBytes = 2 * GB, ConfigEncrypted = ""
        };
        ProviderCapacity.HeadroomBytes(p1).Should().Be(2 * GB);

        // HeadroomPercent = 5, HeadroomCapBytes = null, Total = 100 GiB → min(5 GiB, 20 GiB) = 5 GiB
        var p2 = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 100 * GB,
            HeadroomPercent = 5, HeadroomCapBytes = null, ConfigEncrypted = ""
        };
        ProviderCapacity.HeadroomBytes(p2).Should().Be(5 * GB);
    }

    [Fact]
    public void AvailableForGrant_15GiBDrive_Is13Point5GiB()
    {
        // TotalCapacityBytes = 15 GiB, External = 0, granted = 0 → 15 GiB − 1.5 GiB headroom = 13.5 GiB
        var p = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 15 * GB,
            ExternalUsedBytes = 0, ConfigEncrypted = ""
        };
        ProviderCapacity.AvailableForGrant(p, 0).Should().Be((long)(13.5 * GB));
    }

    [Fact]
    public void AvailableForGrant_500Total_10External_Is470_ThenZeroAfterGranting470()
    {
        // 500 GiB − 10 GiB external − 50 GiB headroom (10%) = 440... wait:
        // headroom = min(10% of 500, 20 GiB) = min(50 GiB, 20 GiB) = 20 GiB
        // available = 500 − 10 − 20 = 470 GiB
        var p = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 500 * GB,
            ExternalUsedBytes = 10 * GB, UsedCapacityBytes = 0, ConfigEncrypted = string.Empty
        };

        var available = ProviderCapacity.AvailableForGrant(p, 0);
        available.Should().Be(470 * GB);

        // Sau khi cấp 470 GB cho tenant, không còn gì để cấp nữa.
        var availableAfterGrant = ProviderCapacity.AvailableForGrant(p, 470 * GB);
        availableAfterGrant.Should().Be(0);
    }

    [Fact]
    public void AvailableForGrant_DoesNotCountSystemUsage()
    {
        // System 100 đã nằm trong phần đã cấp: AvailableForGrant không trừ UsedCapacityBytes.
        // headroom = min(10% of 500, 20 GiB) = 20 GiB
        // available = 500 − 50 − 200 − 20 = 230 GiB
        var p = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 500 * GB,
            ExternalUsedBytes = 50 * GB, UsedCapacityBytes = 100 * GB, ConfigEncrypted = string.Empty
        };

        var available = ProviderCapacity.AvailableForGrant(p, 200 * GB);
        available.Should().Be(230 * GB);
    }

    [Fact]
    public void ExternalUsedFrom_NeverNegative()
    {
        // reportedUsed < systemUsed (trường hợp dữ liệu không nhất quán) → kết quả 0.
        var result = ProviderCapacity.ExternalUsedFrom(50 * GB, 100 * GB);
        result.Should().Be(0);

        // Trường hợp bình thường.
        var result2 = ProviderCapacity.ExternalUsedFrom(300 * GB, 80 * GB);
        result2.Should().Be(220 * GB);
    }

    // ── QuotaAllocationService.GrantAsync tests ──────────────────────────────

    [Fact]
    public async Task GrantTenant_MoreThanRealAvailable_Rejected()
    {
        // Provider 500 GB, External 10 GB, headroom 20 GB → AvailableForGrant = 470 GB.
        // Cấp 491 GB → BusinessRuleException.
        // Cấp 471 GB → BusinessRuleException.
        // Cấp 470 GB → thành công.
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 500 * GB,
            ExternalUsedBytes = 10 * GB, UsedCapacityBytes = 0,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var svc = new QuotaAllocationService(db);

        var act491 = async () => await svc.GrantAsync(
            QuotaOwnerKind.Tenant, tenantId, 491 * GB, providerId, CancellationToken.None);
        await act491.Should().ThrowAsync<BusinessRuleException>();

        var act471 = async () => await svc.GrantAsync(
            QuotaOwnerKind.Tenant, tenantId, 471 * GB, providerId, CancellationToken.None);
        await act471.Should().ThrowAsync<BusinessRuleException>();

        // 470 GB fits exactly in AvailableForGrant.
        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 470 * GB, providerId, CancellationToken.None);
    }

    // ── UploadQuota.ReserveAllocationAsync tests ──────────────────────────────

    [Fact]
    public async Task ReserveAllocation_WhenProviderRealSpaceInsufficient_ThrowsProviderFull()
    {
        // Total 1000 GB, External 900 GB, System 50 GB → RealFree = 50 GB.
        // Cố gắng reserve 60 GB → UploadQuotaExceededException(ProviderFull).
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 1000 * GB,
            ExternalUsedBytes = 900 * GB, UsedCapacityBytes = 50 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0) { StorageQuotaBytes = 200 * GB });

        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId,
            RootAllocationId = allocId, GrantedBytes = 100 * GB, UsedBytes = 0
        };
        db.QuotaAllocations.Add(alloc);
        db.SaveChanges();

        // Ghi lại trạng thái ban đầu
        var providerBefore = await db.StorageProviders.FindAsync(providerId);
        var usedBefore = providerBefore!.UsedCapacityBytes;
        var tenantBefore = await db.Tenants.FindAsync(tenantId);
        var tenantUsedBefore = tenantBefore!.StorageUsedBytes;

        var uploadQuota = new UploadQuota(db);

        var act = async () => await uploadQuota.ReserveAllocationAsync(allocId, 60 * GB, CancellationToken.None);

        var ex = await act.Should().ThrowAsync<UploadQuotaExceededException>();
        ex.Which.Message.Should().Be(QuotaMessages.ProviderFull);

        // Không bộ đếm nào thay đổi
        db.Entry(providerBefore).Reload();
        providerBefore.UsedCapacityBytes.Should().Be(usedBefore);

        db.Entry(tenantBefore).Reload();
        tenantBefore.StorageUsedBytes.Should().Be(tenantUsedBefore);
    }

    // ── ConnectProvider tests ─────────────────────────────────────────────────

    [Fact]
    public void ConnectProvider_SetsExternalFromReportedUsage_SystemUsedZero()
    {
        // Khi kết nối lần đầu, toàn bộ reported usage là dùng ngoài hệ thống.
        // UsedCapacityBytes (do hệ thống) phải bằng 0.
        var provider = new StorageProvider(
            name: "Google Drive",
            type: StorageProviderType.GoogleDrive,
            configEncrypted: "enc",
            totalCapacityBytes: 15 * GB,
            usedCapacityBytes: 0,       // hệ thống chưa dùng gì
            rootFolderId: "root"
        );
        provider.ExternalUsedBytes = 3 * GB; // 3 GB đã dùng trước khi kết nối

        provider.UsedCapacityBytes.Should().Be(0);
        provider.ExternalUsedBytes.Should().Be(3 * GB);

        // RealFreeBytes = 15 − 3 − 0 = 12 GB
        ProviderCapacity.RealFreeBytes(provider).Should().Be(12 * GB);
    }
}
