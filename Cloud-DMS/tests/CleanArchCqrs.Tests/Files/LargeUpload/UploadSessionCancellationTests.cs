using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Moq;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

public sealed class UploadSessionCancellationTests
{
    [Theory]
    [InlineData(FileUploadStatus.Pending)]
    [InlineData(FileUploadStatus.Completing)]
    public async Task CancellationRefundsOnceAndHoldsPhysicalChargesUntilCleanup(FileUploadStatus state)
    {
        using var db = TestDbContextFactory.Create();
        var (provider, tenant, department, user, allocation) = LargeUploadTestHarness.Seed(db, allocUsed: 1500);
        provider.UsedCapacityBytes = 1500; provider.StagingUsedBytes = 1000;
        tenant.StorageUsedBytes = 1500;
        var session = new FileUploadSession { TenantId = tenant.Id, UserId = user.Id, QuotaUserId = user.Id,
            ProviderId = provider.Id, DepartmentId = department.Id, QuotaAllocationId = allocation.Id,
            ReservedBytes = 1000, QuotaReservedBytes = 1000, ProviderReservedBytes = 1000,
            Status = state, ObjectKey = "original-key", MultipartUploadId = "provider-session" };
        db.FileUploadSessions.Add(session); await db.SaveChangesAsync();
        var cancellations = new UploadSessionCancellation(db, new UploadQuota(db));
        Assert.True(await cancellations.CancelAsync(session, FileUploadStatus.Failed, default, includeCompleting: true, cleanupKey: "resolved-key"));
        Assert.False(await cancellations.CancelAsync(session, FileUploadStatus.Failed, default, includeCompleting: true));
        Assert.Equal(500, allocation.UsedBytes);
        Assert.Equal(500, tenant.StorageUsedBytes);
        Assert.Equal(1500, provider.UsedCapacityBytes);
        Assert.Equal(1000, provider.StagingUsedBytes);
        Assert.Equal(1000, session.ReservedBytes);
        Assert.Equal(1000, session.QuotaReservedBytes);
        Assert.NotNull(session.QuotaReleasedAt);

        var storage = new Mock<IStorageService>();
        storage.As<IMultipartObjectStorage>().Setup(s => s.InspectAsync("resolved-key", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(1000, "application/zip"));
        storage.Setup(s => s.DeleteFileAsync("resolved-key", It.IsAny<CancellationToken>())).ReturnsAsync(false);
        Assert.False(await cancellations.CleanupAsync(session, storage.As<IMultipartObjectStorage>().Object, default));
        Assert.Null(session.StorageCleanedAt);
        Assert.Equal(1500, provider.UsedCapacityBytes);
        storage.Setup(s => s.DeleteFileAsync("resolved-key", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        Assert.True(await cancellations.CleanupAsync(session, storage.As<IMultipartObjectStorage>().Object, default));
        Assert.True(await cancellations.CleanupAsync(session, storage.As<IMultipartObjectStorage>().Object, default));
        Assert.Equal(500, provider.UsedCapacityBytes);
        Assert.Equal(0, provider.StagingUsedBytes);
        Assert.NotNull(session.StorageReservationReleasedAt);
        storage.Verify(s => s.DeleteFileAsync("resolved-key", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task CompletedAndLegacyFailedSessionsNeverReceiveAnAutomaticRefund()
    {
        using var db = TestDbContextFactory.Create();
        var (provider, tenant, _, user, allocation) = LargeUploadTestHarness.Seed(db, allocUsed: 1000);
        var service = new UploadSessionCancellation(db, new UploadQuota(db));
        foreach (var state in new[] { FileUploadStatus.Completed, FileUploadStatus.Failed, FileUploadStatus.Expired })
        {
            var session = new FileUploadSession { UserId = user.Id, TenantId = tenant.Id, ProviderId = provider.Id,
                QuotaAllocationId = allocation.Id, QuotaReservedBytes = 1000, Status = state };
            db.FileUploadSessions.Add(session); await db.SaveChangesAsync();
            Assert.False(await service.CancelAsync(session, FileUploadStatus.Failed, default, includeCompleting: true));
        }
        Assert.Equal(1000, allocation.UsedBytes);
    }
}
