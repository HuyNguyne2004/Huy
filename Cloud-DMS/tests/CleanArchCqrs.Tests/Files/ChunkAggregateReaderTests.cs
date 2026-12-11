using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Files;

public class ChunkAggregateReaderTests
{
    private static FileChunk MakeChunk(long offset, long size, ChunkStatus status = ChunkStatus.Pending, Guid? providerId = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            FileContentVersionId = Guid.NewGuid(),
            SequenceNumber = 0,
            Offset = offset,
            SizeBytes = size,
            ObjectKey = $"minio-key-{offset}",
            StorageProviderId = providerId,
            AllocationId = Guid.NewGuid(),
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow,
        };

    private static byte[] MakeBytes(int length, byte fill = 0xAA)
    {
        var buf = new byte[length];
        Array.Fill(buf, fill);
        return buf;
    }

    [Fact]
    public async Task Test_SingleChunk_ReadRange()
    {
        // Single chunk [0..1023] in MinIO; read offset 10..20 (length 10)
        var chunk = MakeChunk(0, 1024);
        var expectedBytes = MakeBytes(10, 0x01);

        var minio = new FakeMinioBufferService();
        minio.RegisterRange(chunk.ObjectKey, 10, 10, expectedBytes);

        var reader = new ChunkAggregateReader(
            new[] { chunk },
            minio,
            new Dictionary<Guid, IRangeObjectStorage>());

        using var stream = await reader.OpenRangeAsync("ignored", 10, 10, CancellationToken.None);
        var buf = new byte[10];
        var read = await stream.ReadAsync(buf);
        Assert.Equal(10, read);
        Assert.Equal(expectedBytes, buf[..read]);
        Assert.Equal(1, minio.CallCount);
    }

    [Fact]
    public async Task Test_TwoChunks_ReadAcrossBoundary()
    {
        // chunk0 [0..1023], chunk1 [1024..2047]
        // read offset 1000, length 100 → last 24 bytes of chunk0 + first 76 bytes of chunk1
        var chunk0 = MakeChunk(0, 1024);
        var chunk0Bytes = MakeBytes(24, 0xAA);
        var chunk1 = MakeChunk(1024, 1024);
        var chunk1Bytes = MakeBytes(76, 0xBB);

        var minio = new FakeMinioBufferService();
        minio.RegisterRange(chunk0.ObjectKey, 1000, 24, chunk0Bytes);  // chunkOffset = 1000-0=1000, length=24
        minio.RegisterRange(chunk1.ObjectKey, 0, 76, chunk1Bytes);     // chunkOffset = 1024-1024=0, length=76

        var reader = new ChunkAggregateReader(
            new[] { chunk0, chunk1 },
            minio,
            new Dictionary<Guid, IRangeObjectStorage>());

        using var stream = await reader.OpenRangeAsync("ignored", 1000, 100, CancellationToken.None);
        var buf = new byte[100];
        var totalRead = 0;
        while (totalRead < 100)
        {
            var n = await stream.ReadAsync(buf.AsMemory(totalRead));
            if (n == 0) break;
            totalRead += n;
        }
        Assert.Equal(100, totalRead);
        Assert.Equal(chunk0Bytes, buf[..24]);
        Assert.Equal(chunk1Bytes, buf[24..]);
        Assert.Equal(2, minio.CallCount);
    }

    [Fact]
    public async Task Test_PendingChunk_ReadFromMinIO()
    {
        // Chunk has Status=Pending — should read from MinIO regardless of StorageProviderId
        var pid = Guid.NewGuid();
        var chunk = MakeChunk(0, 100, ChunkStatus.Pending, pid);
        var expected = MakeBytes(50, 0xCC);

        var minio = new FakeMinioBufferService();
        minio.RegisterRange(chunk.ObjectKey, 0, 50, expected);

        // even if a provider is registered, Pending should still use MinIO
        var fakeProvider = new FakeRangeStorage();
        var reader = new ChunkAggregateReader(
            new[] { chunk },
            minio,
            new Dictionary<Guid, IRangeObjectStorage> { [pid] = fakeProvider });

        using var stream = await reader.OpenRangeAsync("ignored", 0, 50, CancellationToken.None);
        var buf = new byte[50];
        await stream.ReadAsync(buf);
        Assert.Equal(expected, buf);
        Assert.Equal(1, minio.CallCount);
        Assert.Equal(0, fakeProvider.CallCount);
    }

    [Fact]
    public async Task Test_OnDriveChunk_ReadFromDrive()
    {
        // Chunk has Status=OnDrive, StorageProviderId set → should read from cloud provider
        var pid = Guid.NewGuid();
        var chunk = MakeChunk(0, 100, ChunkStatus.OnDrive, pid);
        var expected = MakeBytes(100, 0xDD);

        var minio = new FakeMinioBufferService();
        var fakeProvider = new FakeRangeStorage();
        fakeProvider.RegisterRange(chunk.ObjectKey, 0, 100, expected);

        var reader = new ChunkAggregateReader(
            new[] { chunk },
            minio,
            new Dictionary<Guid, IRangeObjectStorage> { [pid] = fakeProvider });

        using var stream = await reader.OpenRangeAsync("ignored", 0, 100, CancellationToken.None);
        var buf = new byte[100];
        await stream.ReadAsync(buf);
        Assert.Equal(expected, buf);
        Assert.Equal(0, minio.CallCount);
        Assert.Equal(1, fakeProvider.CallCount);
    }

    // ── Test doubles ──────────────────────────────────────────────────────────

    private sealed class FakeMinioBufferService : IMinioBufferService
    {
        private readonly Dictionary<(string key, long offset, long length), byte[]> _ranges = new();
        public int CallCount { get; private set; }

        public void RegisterRange(string key, long offset, long length, byte[] data) =>
            _ranges[(key, offset, length)] = data;

        public Task<Stream> OpenRangeAsync(string objectKey, long offset, long length, CancellationToken ct)
        {
            CallCount++;
            if (_ranges.TryGetValue((objectKey, offset, length), out var data))
                return Task.FromResult<Stream>(new MemoryStream(data));
            throw new InvalidOperationException($"Unexpected call: OpenRange({objectKey}, {offset}, {length})");
        }

        public Task<Stream> DownloadAsync(string objectKey, CancellationToken ct) => throw new NotImplementedException();
        public Task<string> BeginMultipartAsync(string objectKey, string contentType, CancellationToken ct) => throw new NotImplementedException();
        public Task<Uri> PresignPartAsync(string objectKey, string uploadId, int partNumber, TimeSpan ttl, CancellationToken ct) => throw new NotImplementedException();
        public Task CompleteMultipartAsync(string objectKey, string uploadId, IReadOnlyList<MultipartPart> parts, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<MultipartPart>> ListPartsAsync(string objectKey, string uploadId, CancellationToken ct) => throw new NotImplementedException();
        public Task DeleteAsync(string objectKey, CancellationToken ct) => throw new NotImplementedException();
        public Task PutAsync(string objectKey, Stream stream, string contentType, CancellationToken ct) => throw new NotImplementedException();
        public Task<long> GetUsedBytesAsync(CancellationToken ct) => throw new NotImplementedException();
        public bool IsEnabled => true;
        public bool ExceedsCapacity(long currentUsedBytes, long additionalBytes) => false;
    }

    private sealed class FakeRangeStorage : IRangeObjectStorage
    {
        private readonly Dictionary<(string key, long offset, long length), byte[]> _ranges = new();
        public int CallCount { get; private set; }

        public void RegisterRange(string key, long offset, long length, byte[] data) =>
            _ranges[(key, offset, length)] = data;

        public Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
        {
            CallCount++;
            if (_ranges.TryGetValue((key, offset, length), out var data))
                return Task.FromResult<Stream>(new MemoryStream(data));
            throw new InvalidOperationException($"Unexpected call: OpenRange({key}, {offset}, {length})");
        }
    }
}
