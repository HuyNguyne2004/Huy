using CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaFeatureMetrics;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-47: GetQuotaFeatureMetricsQuery — đếm theo trạng thái, thời gian xử lý trung bình
/// (CreatedAt -> DecidedAt), và số account ProvisioningState == Failed hiện tại.
/// </summary>
public class GetQuotaFeatureMetricsQueryHandlerTests
{
    private static QuotaRequest MakeRequest(QuotaRequestStatus status)
        => new()
        {
            Id = Guid.NewGuid(),
            RequesterId = Guid.NewGuid(),
            ApproverId = Guid.NewGuid(),
            QuotaType = "Storage",
            CurrentQuotaBytes = 1,
            RequestedAdditionalBytes = 1,
            Reason = "test",
            Status = status
        };

    // AppDbContext ghi đè CreatedAt khi Added (UpdateAuditableEntities) — phải insert trước, rồi chỉnh
    // CreatedAt/DecidedAt và SaveChanges lần 2 (Modified giữ nguyên CreatedAt đã chỉnh).
    private static async Task ApplyTimestampsAsync(
        Infrastructure.Persistence.AppDbContext context, QuotaRequest request, DateTime createdAt, DateTime? decidedAt)
    {
        request.CreatedAt = createdAt;
        request.DecidedAt = decidedAt;
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Handle_CountsByStatus_WithinDateRange()
    {
        using var context = TestDbContextFactory.Create();
        var now = DateTime.UtcNow;

        var pending = MakeRequest(QuotaRequestStatus.Pending);
        var approved = MakeRequest(QuotaRequestStatus.Approved);
        var partially = MakeRequest(QuotaRequestStatus.PartiallyApproved);
        var rejected = MakeRequest(QuotaRequestStatus.Rejected);
        var cancelled = MakeRequest(QuotaRequestStatus.Cancelled);
        var outOfRange = MakeRequest(QuotaRequestStatus.Pending);

        context.QuotaRequests.AddRange(pending, approved, partially, rejected, cancelled, outOfRange);
        await context.SaveChangesAsync();

        await ApplyTimestampsAsync(context, pending, now.AddDays(-1), null);
        await ApplyTimestampsAsync(context, approved, now.AddDays(-2), now.AddDays(-1));
        await ApplyTimestampsAsync(context, partially, now.AddDays(-3), now.AddDays(-2));
        await ApplyTimestampsAsync(context, rejected, now.AddDays(-1), now);
        await ApplyTimestampsAsync(context, cancelled, now.AddDays(-1), null);
        // Ngoài khoảng thời gian lọc — không được đếm.
        await ApplyTimestampsAsync(context, outOfRange, now.AddDays(-30), null);

        var handler = new GetQuotaFeatureMetricsQueryHandler(context);
        var result = await handler.Handle(
            new GetQuotaFeatureMetricsQuery(now.AddDays(-10), now.AddDays(1)), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value!;
        dto.PendingCount.Should().Be(1);
        dto.ApprovedCount.Should().Be(1);
        dto.PartiallyApprovedCount.Should().Be(1);
        dto.RejectedCount.Should().Be(1);
        dto.CancelledCount.Should().Be(1);
    }

    [Fact]
    public async Task Handle_AverageProcessingTime_OnlyCountsDecidedRequests()
    {
        using var context = TestDbContextFactory.Create();
        var now = DateTime.UtcNow;

        var approved = MakeRequest(QuotaRequestStatus.Approved);
        var rejected = MakeRequest(QuotaRequestStatus.Rejected);
        var pending = MakeRequest(QuotaRequestStatus.Pending);
        context.QuotaRequests.AddRange(approved, rejected, pending);
        await context.SaveChangesAsync();

        // 2 giờ và 4 giờ xử lý -> trung bình 3 giờ. Request Pending chưa quyết định -> không tính vào TB.
        await ApplyTimestampsAsync(context, approved, now.AddHours(-2), now);
        await ApplyTimestampsAsync(context, rejected, now.AddHours(-4), now);
        await ApplyTimestampsAsync(context, pending, now, null);

        var handler = new GetQuotaFeatureMetricsQueryHandler(context);
        var result = await handler.Handle(new GetQuotaFeatureMetricsQuery(null, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.AverageProcessingTimeHours.Should().BeApproximately(3.0, 0.01);
    }

    [Fact]
    public async Task Handle_NoDecidedRequests_AverageProcessingTimeIsNull()
    {
        using var context = TestDbContextFactory.Create();
        context.QuotaRequests.Add(MakeRequest(QuotaRequestStatus.Pending));
        await context.SaveChangesAsync();

        var handler = new GetQuotaFeatureMetricsQueryHandler(context);
        var result = await handler.Handle(new GetQuotaFeatureMetricsQuery(null, null), CancellationToken.None);

        result.Value!.AverageProcessingTimeHours.Should().BeNull();
    }

    [Fact]
    public async Task Handle_EmptyDatabase_ReturnsZeroCountsAndNullAverage()
    {
        using var context = TestDbContextFactory.Create();
        var result = await new GetQuotaFeatureMetricsQueryHandler(context)
            .Handle(new(null, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value!;
        dto.PendingCount.Should().Be(0); dto.ApprovedCount.Should().Be(0);
        dto.PartiallyApprovedCount.Should().Be(0); dto.RejectedCount.Should().Be(0);
        dto.CancelledCount.Should().Be(0); dto.FailedProvisioningAccountCount.Should().Be(0);
        dto.AverageProcessingTimeHours.Should().BeNull();
    }

    [Fact]
    public async Task Handle_AverageUsesInclusiveCreatedAtRange_AndPreservesFractionalHours()
    {
        using var context = TestDbContextFactory.Create();
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(1);
        var first = MakeRequest(QuotaRequestStatus.Approved);
        var last = MakeRequest(QuotaRequestStatus.Rejected);
        var excluded = MakeRequest(QuotaRequestStatus.Approved);
        var pending = MakeRequest(QuotaRequestStatus.Pending);
        context.QuotaRequests.AddRange(first, last, excluded, pending);
        await context.SaveChangesAsync();
        await ApplyTimestampsAsync(context, first, from, from.AddMinutes(30));
        await ApplyTimestampsAsync(context, last, to, to.AddMinutes(90));
        await ApplyTimestampsAsync(context, excluded, from.AddTicks(-1), to.AddHours(100));
        await ApplyTimestampsAsync(context, pending, from.AddHours(1), null);

        var result = await new GetQuotaFeatureMetricsQueryHandler(context).Handle(new(from, to), default);

        result.Value!.AverageProcessingTimeHours.Should().BeApproximately(1, 1e-10);
        result.Value.ApprovedCount.Should().Be(1); result.Value.RejectedCount.Should().Be(1);
        result.Value.PendingCount.Should().Be(1);
        result.Value.FromDate.Should().Be(from); result.Value.ToDate.Should().Be(to);

        var emptyRange = await new GetQuotaFeatureMetricsQueryHandler(context)
            .Handle(new(to.AddDays(2), to.AddDays(3)), default);
        emptyRange.Value!.AverageProcessingTimeHours.Should().BeNull();
        emptyRange.Value.ApprovedCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CountsFailedProvisioningAccounts_NotFilteredByDate()
    {
        using var context = TestDbContextFactory.Create();
        context.Users.AddRange(
            new User
            {
                Id = Guid.NewGuid(), Email = "a@x.com", FirstName = "A", LastName = "A",
                IsActive = true, ProvisioningState = UserProvisioningState.Failed
            },
            new User
            {
                Id = Guid.NewGuid(), Email = "b@x.com", FirstName = "B", LastName = "B",
                IsActive = true, ProvisioningState = UserProvisioningState.Ready
            });
        await context.SaveChangesAsync();

        var handler = new GetQuotaFeatureMetricsQueryHandler(context);
        var result = await handler.Handle(new GetQuotaFeatureMetricsQuery(null, null), CancellationToken.None);

        result.Value!.FailedProvisioningAccountCount.Should().Be(1);
    }
}
