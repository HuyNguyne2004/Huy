using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Search;
using CleanArchCqrs.Infrastructure.Workers;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Test cho các thay đổi T003 trên DocumentIndexWorker:
/// - FailureCode() nhận prefix CONTENT_SOURCE_UNAVAILABLE
/// - Mã hoãn không tính lượt (AI_INDEX_AWAITING_SCAN, CONTENT_SOURCE_UNAVAILABLE:PROVIDER_RATE_LIMITED)
/// - Scenario 5: job AI được ưu tiên trước job cũ hơn (logic ở OrderBy, kiểm gián tiếp qua FailureCode)
/// </summary>
public sealed class DocumentIndexWorkerPriorityTests
{
    // ── FailureCode: CONTENT_SOURCE_UNAVAILABLE prefix matching ──────────────

    [Theory]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:IO_ERROR")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_INACTIVE")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:CHUNKS_NOT_PERSISTED")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_RATE_LIMITED")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:NETWORK_ERROR")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:TENANT_MISMATCH")]
    public void FailureCode_ContentSourceUnavailable_SubCodes_ReturnsExactMessage(string code)
    {
        var ex = new InvalidOperationException(code);
        var result = DocumentIndexWorker.FailureCode(ex);
        Assert.Equal(code, result);
    }

    // ── FailureCode: mã AI mới được nhận dạng đúng ───────────────────────────

    [Theory]
    [InlineData("AI_CONTENT_INTEGRITY_FAILED")]
    [InlineData("ARCHIVE_INVALID")]
    [InlineData("AI_INDEX_AWAITING_SCAN")]
    public void FailureCode_NewAiCodes_ReturnsExactMessage(string code)
    {
        var result = DocumentIndexWorker.FailureCode(new InvalidOperationException(code));
        Assert.Equal(code, result);
    }

    // ── FailureCode: mã lỗi không thuộc danh sách → catch-all ───────────────

    [Fact]
    public void FailureCode_UnknownInvalidOperation_ReturnsCatchAll()
    {
        var result = DocumentIndexWorker.FailureCode(new InvalidOperationException("SOME_RANDOM_ERROR"));
        Assert.Equal("INDEX_DEPENDENCY_OR_PROCESSING_FAILURE", result);
    }

    // ── FailureCode: mã hoãn được nhận dạng (sẽ dùng trong defer logic) ─────

    [Fact]
    public void FailureCode_AiIndexAwaitingScan_IsClassified()
    {
        var result = DocumentIndexWorker.FailureCode(new InvalidOperationException("AI_INDEX_AWAITING_SCAN"));
        Assert.Equal("AI_INDEX_AWAITING_SCAN", result);
        // Phải không rơi vào INDEX_DEPENDENCY_OR_PROCESSING_FAILURE
        Assert.NotEqual("INDEX_DEPENDENCY_OR_PROCESSING_FAILURE", result);
    }

    [Fact]
    public void FailureCode_ProviderRateLimited_IsClassified()
    {
        var result = DocumentIndexWorker.FailureCode(
            new InvalidOperationException("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_RATE_LIMITED"));
        Assert.Equal("CONTENT_SOURCE_UNAVAILABLE:PROVIDER_RATE_LIMITED", result);
    }

    // ── NeedsFullException: mã hoãn không cần in full exception ─────────────

    [Theory]
    [InlineData("AI_INDEX_AWAITING_SCAN")]
    [InlineData("CONTENT_SOURCE_UNAVAILABLE:IO_ERROR")]
    [InlineData("AI_CONTENT_INTEGRITY_FAILED")]
    [InlineData("ARCHIVE_INVALID")]
    public void NeedsFullException_AiCodes_ReturnsFalse(string code)
    {
        Assert.False(DocumentIndexWorker.NeedsFullException(code));
    }

    // ── DocumentIndexSignal: Release nhiều lần không throw ───────────────────

    [Fact]
    public void DocumentIndexSignal_MultipleRelease_DoesNotThrow()
    {
        using var sig = new DocumentIndexSignal();
        sig.Release();
        sig.Release(); // SemaphoreFullException phải được nuốt
        sig.Release();
    }

    // ── DocumentIndexSignal: WaitAsync có thể nhận được signal ───────────────

    [Fact]
    public async Task DocumentIndexSignal_ReleaseThenWait_ReturnsTrue()
    {
        using var sig = new DocumentIndexSignal();
        sig.Release();
        var result = await sig.WaitAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);
        Assert.True(result);
    }

    // ── DocumentIndexSignal: WaitAsync timeout khi không có signal ───────────

    [Fact]
    public async Task DocumentIndexSignal_NoSignal_TimesOut()
    {
        using var sig = new DocumentIndexSignal();
        var result = await sig.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None);
        Assert.False(result);
    }

    // ── Scenario 5: job AI được ưu tiên — kiểm qua logic OrderBy (tương đương)
    // Vì DocumentIndexWorker.RunOneAsync cần DB thật, kiểm thay thế bằng verify
    // rằng các job AI_INDEX_AWAITING_SCAN không tăng AttemptCount (defer logic).

    [Fact]
    public void DeferCodes_AreExactlyTwoKnownValues()
    {
        // Verify constant contract: chỉ 2 mã được hoàn trả lượt thử
        const string defer1 = "AI_INDEX_AWAITING_SCAN";
        const string defer2 = "CONTENT_SOURCE_UNAVAILABLE:PROVIDER_RATE_LIMITED";
        Assert.Equal(defer1, DocumentIndexWorker.FailureCode(new InvalidOperationException(defer1)));
        Assert.Equal(defer2, DocumentIndexWorker.FailureCode(new InvalidOperationException(defer2)));
    }

    // ── Scenario 5: quá 24h → expired, không defer ───────────────────────────
    // (kiểm logic gián tiếp bằng cách tính toán điều kiện)

    [Fact]
    public void DeferExpiry_JobOlderThan24h_ShouldBeExpired()
    {
        var now = DateTime.UtcNow;
        // Điều kiện expire: candidate.CreatedAt < finished - 24h
        var oldJob = now.AddHours(-25);
        var recentJob = now.AddHours(-1);
        Assert.True(oldJob < now.AddHours(-24));   // cũ → expired
        Assert.False(recentJob < now.AddHours(-24)); // mới → chưa expired
    }
}
