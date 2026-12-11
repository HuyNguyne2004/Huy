namespace CleanArchCqrs.Infrastructure.Search;

/// <summary>
/// Signal đánh thức DocumentIndexWorker ngay khi có job mới thay vì chờ delay 5 giây.
/// Singleton — dùng SemaphoreSlim(0,1) để Release() an toàn khi semaphore đã đầy.
/// </summary>
public sealed class DocumentIndexSignal : IDisposable
{
    private readonly SemaphoreSlim _sem = new(0, 1);

    /// <summary>Báo có job mới. Gọi nhiều lần liên tiếp không lỗi.</summary>
    public void Release()
    {
        try { _sem.Release(); }
        catch (SemaphoreFullException) { } // đã có signal chưa xử lý → bỏ qua
    }

    /// <summary>Chờ signal hoặc hết timeout. Trả false nếu timeout, true nếu được đánh thức.</summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) =>
        _sem.WaitAsync(timeout, ct);

    public void Dispose() => _sem.Dispose();
}
