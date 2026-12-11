using System.Security.Cryptography;

namespace CleanArchCqrs.Infrastructure.Search;

/// <summary>
/// Stream wrapper dùng riêng cho pipeline AI: đọc từ nguồn, ghi vào file tạm,
/// tính SHA-256 incremental và đếm byte. Không gọi ClamAV.
/// Nếu BytesRead vượt maxBytes thì dừng (trả 0, ReachedEnd = false).
/// </summary>
internal sealed class HashingCaptureStream(Stream source, Stream capture, long maxBytes) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// <summary>Số byte đã đọc từ nguồn.</summary>
    public long BytesRead { get; private set; }

    /// <summary>True nếu đọc hết nguồn (source trả 0) trước khi vượt giới hạn.</summary>
    public bool ReachedEnd { get; private set; }

    /// <summary>Lấy hash SHA-256 hex-lowercase của toàn bộ bytes đã đọc.</summary>
    public string FinishHash() => Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        // Dừng an toàn nếu đã vượt giới hạn
        if (BytesRead >= maxBytes)
            return 0;

        var read = await source.ReadAsync(buffer, ct);
        if (read == 0) { ReachedEnd = true; return 0; }

        BytesRead = checked(BytesRead + read);
        if (BytesRead > maxBytes)
        {
            // Vượt ngưỡng → dừng mà không ghi thêm (ReachedEnd giữ false)
            return 0;
        }

        _hash.AppendData(buffer.Span[..read]);
        await capture.WriteAsync(buffer[..read], ct);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
