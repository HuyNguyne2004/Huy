using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Archives;

namespace CleanArchCqrs.Tests.Files;

public sealed class ZipManifestReaderTests
{
    private sealed class Storage(byte[] prefix, byte[] suffix, long payloadLength) : IRangeObjectStorage
    {
        public readonly List<(long Offset, long Length)> Reads = new();
        public long Size => prefix.Length + payloadLength + suffix.Length;
        public Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
        {
            Reads.Add((offset, length));
            if (length > 16 * 1024 * 1024 || offset < 0 || offset + length > Size) throw new InvalidDataException();
            var data = new byte[(int)length];
            for (var i = 0; i < data.Length; i++)
            {
                var at = offset + i;
                data[i] = at < prefix.Length ? prefix[(int)at]
                    : at >= prefix.Length + payloadLength ? suffix[(int)(at - prefix.Length - payloadLength)] : (byte)0;
            }
            return Task.FromResult<Stream>(new MemoryStream(data));
        }
    }

    [Fact]
    public async Task ReadsRealZipAndStreamsOriginalWithCrcVerification()
    {
        var original = Encoding.UTF8.GetBytes("Original document bytes");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        { using var output = zip.CreateEntry("report.txt", CompressionLevel.Fastest).Open(); output.Write(original); }
        var bytes = buffer.ToArray();
        var storage = new Storage(bytes, [], 0);
        var members = await new ZipManifestReader().ReadAsync(storage, "object", bytes.Length, "file", "report.txt", 100000, default);
        Assert.Equal(original.Length, Assert.Single(members).SizeBytes);
        await using var input = await new ZipRangeExtractor().OpenEntryAsync(storage, "object", bytes.Length, "report.txt", original.Length, default);
        using var decoded = new MemoryStream(); await input.CopyToAsync(decoded);
        Assert.Equal(original, decoded.ToArray());
    }

    [Fact]
    public async Task ValidatesFiveGiBZip64UsingBoundedRangesAndNoWholeObjectGet()
    {
        const long size = 5L * 1024 * 1024 * 1024;
        var name = Encoding.UTF8.GetBytes("large.bin");
        var prefix = new byte[30 + name.Length + 20]; var suffix = new byte[46 + name.Length + 20 + 56 + 20 + 22];
        void U16(byte[] b, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), value);
        void U32(byte[] b, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), value);
        void U64(byte[] b, int at, long value) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(at), value);
        void Extra(byte[] b, int at) { U16(b, at, 1); U16(b, at + 2, 16); U64(b, at + 4, size); U64(b, at + 12, size); }
        U32(prefix, 0, 0x04034b50); U16(prefix, 4, 45); U16(prefix, 6, 0x800);
        U32(prefix, 18, uint.MaxValue); U32(prefix, 22, uint.MaxValue); U16(prefix, 26, (ushort)name.Length); U16(prefix, 28, 20);
        name.CopyTo(prefix, 30); Extra(prefix, 30 + name.Length);
        U32(suffix, 0, 0x02014b50); U16(suffix, 4, 45); U16(suffix, 6, 45); U16(suffix, 8, 0x800);
        U32(suffix, 20, uint.MaxValue); U32(suffix, 24, uint.MaxValue); U16(suffix, 28, (ushort)name.Length); U16(suffix, 30, 20);
        name.CopyTo(suffix, 46); Extra(suffix, 46 + name.Length);
        var end64 = 46 + name.Length + 20; var directoryOffset = prefix.Length + size;
        U32(suffix, end64, 0x06064b50); U64(suffix, end64 + 4, 44); U16(suffix, end64 + 12, 45); U16(suffix, end64 + 14, 45);
        U64(suffix, end64 + 24, 1); U64(suffix, end64 + 32, 1); U64(suffix, end64 + 40, end64); U64(suffix, end64 + 48, directoryOffset);
        U32(suffix, end64 + 56, 0x07064b50); U64(suffix, end64 + 64, directoryOffset + end64); U32(suffix, end64 + 72, 1);
        U32(suffix, suffix.Length - 22, 0x06054b50); U16(suffix, suffix.Length - 14, 1); U16(suffix, suffix.Length - 12, 1);
        U32(suffix, suffix.Length - 10, (uint)end64); U32(suffix, suffix.Length - 6, uint.MaxValue);
        var storage = new Storage(prefix, suffix, size);
        var members = await new ZipManifestReader().ReadAsync(storage, "object", storage.Size, "file", "large.bin", size + 1024, default);
        Assert.Equal(size, Assert.Single(members).SizeBytes);
        Assert.True(storage.Reads.Sum(x => x.Length) < 70000);
        Assert.All(storage.Reads, request => Assert.True(request.Length <= 65536));
    }

    [Fact]
    public async Task AcceptsServerAutoRenamedLogicalNameRegardlessOfInternalName()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        { using var output = zip.CreateEntry("report.pdf", CompressionLevel.NoCompression).Open(); output.Write("PDF content"u8); }
        var bytes = buffer.ToArray();
        // Tên logic đã bị auto-rename: "report (1).pdf" — tên trong ZIP vẫn là "report.pdf" → phải pass
        var members = await new ZipManifestReader().ReadAsync(new Storage(bytes, [], 0), "object", bytes.Length, "file", "report (1).pdf", 1000, default);
        Assert.Equal("report.pdf", Assert.Single(members).Path);
    }

    [Fact]
    public async Task RejectsRawPayloadAndAnExecutableHiddenInsideAStoreZip()
    {
        var raw = Encoding.UTF8.GetBytes(new string('x', 100)); var storage = new Storage(raw, [], 0);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ZipManifestReader().ReadAsync(storage, "object", raw.Length, "file", "safe.txt", 1000, default));
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        { using var output = zip.CreateEntry("safe.txt", CompressionLevel.NoCompression).Open(); output.Write("MZexecutable"u8); }
        var bytes = buffer.ToArray();
        await Assert.ThrowsAsync<InvalidDataException>(() => new ZipManifestReader().ReadAsync(new Storage(bytes, [], 0), "object", bytes.Length, "file", "safe.txt", 1000, default));
    }
}
