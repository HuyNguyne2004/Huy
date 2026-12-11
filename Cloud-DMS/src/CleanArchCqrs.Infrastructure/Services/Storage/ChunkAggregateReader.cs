using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

/// <summary>Reads a logical byte range by stitching together sub-ranges from each overlapping FileChunk.</summary>
public sealed class ChunkAggregateReader(
    IReadOnlyList<FileChunk> chunks,
    IMinioBufferService minio,
    IReadOnlyDictionary<Guid, IRangeObjectStorage> storageByProvider) : IRangeObjectStorage
{
    // key parameter is ignored — this reader owns its chunks list
    public async Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
    {
        long end = offset + length;
        var parts = new List<(FileChunk chunk, long co, long cl)>();

        foreach (var chunk in chunks)
        {
            long cs = chunk.Offset, ce = chunk.Offset + chunk.SizeBytes;
            if (ce <= offset || cs >= end) continue;
            long overlapStart = Math.Max(offset, cs), overlapEnd = Math.Min(end, ce);
            parts.Add((chunk, overlapStart - cs, overlapEnd - overlapStart));
        }

        if (parts.Count == 0) return Stream.Null;

        if (parts.Count == 1)
        {
            var (c, co, cl) = parts[0];
            return await OpenOne(c, co, cl, ct);
        }

        var streams = new Stream[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var (c, co, cl) = parts[i];
            try { streams[i] = await OpenOne(c, co, cl, ct); }
            catch
            {
                for (int j = 0; j < i; j++) await streams[j].DisposeAsync();
                throw;
            }
        }
        return new ConcatStream(streams);
    }

    private Task<Stream> OpenOne(FileChunk chunk, long chunkOffset, long chunkLength, CancellationToken ct)
    {
        if (chunk.Status == ChunkStatus.OnDrive && chunk.StorageProviderId is { } pid &&
            storageByProvider.TryGetValue(pid, out var ranged))
            return ranged.OpenRangeAsync(chunk.ObjectKey, chunkOffset, chunkLength, ct);
        // Pending or no known provider → MinIO buffer
        return minio.OpenRangeAsync(chunk.ObjectKey, chunkOffset, chunkLength, ct);
    }
}

/// <summary>Reads a sequence of streams as a single forward-only stream.</summary>
internal sealed class ConcatStream(Stream[] parts) : Stream
{
    private int _index;
    private bool _disposed;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count == 0) return 0;
        while (_index < parts.Length)
        {
            int n = parts[_index].Read(buffer, offset, count);
            if (n > 0) return n;
            parts[_index].Dispose();
            _index++;
        }
        return 0;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (buffer.Length == 0) return 0;
        while (_index < parts.Length)
        {
            int n = await parts[_index].ReadAsync(buffer, ct);
            if (n > 0) return n;
            await parts[_index].DisposeAsync();
            _index++;
        }
        return 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            foreach (var s in parts) s.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            foreach (var s in parts) await s.DisposeAsync();
        }
        GC.SuppressFinalize(this);
    }
}

/// <summary>Loads FileChunk rows from DB, resolves providers, and builds a ChunkAggregateReader.</summary>
public sealed class ChunkAggregateReaderFactory(
    IApplicationDbContext db,
    IMinioBufferService minio,
    IStorageServiceFactory storageFactory) : IChunkAggregateReaderFactory
{
    public async Task<IRangeObjectStorage> CreateAsync(Guid fileContentVersionId, CancellationToken ct)
    {
        var chunks = await db.FileChunks.AsNoTracking()
            .Where(c => c.FileContentVersionId == fileContentVersionId)
            .OrderBy(c => c.SequenceNumber)
            .ToListAsync(ct);

        if (chunks.Count == 0)
            throw new InvalidOperationException($"No FileChunk rows for version {fileContentVersionId}.");

        var providerIds = chunks
            .Where(c => c.Status == ChunkStatus.OnDrive && c.StorageProviderId is not null)
            .Select(c => c.StorageProviderId!.Value)
            .Distinct()
            .ToList();

        var storageByProvider = new Dictionary<Guid, IRangeObjectStorage>();
        foreach (var pid in providerIds)
        {
            var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == pid && p.IsActive, ct);
            if (provider is null) continue;
            var svc = storageFactory.CreateService(provider);
            if (svc is IRangeObjectStorage r)
                storageByProvider[pid] = r;
            else
                (svc as IDisposable)?.Dispose();
        }

        return new ChunkAggregateReader(chunks, minio, storageByProvider);
    }
}
