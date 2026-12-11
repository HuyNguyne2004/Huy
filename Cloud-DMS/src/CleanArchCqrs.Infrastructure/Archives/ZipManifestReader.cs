using System.Buffers.Binary;
using System.Text;
using System.IO.Compression;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;

namespace CleanArchCqrs.Infrastructure.Archives;

// ZIP/ZIP64 metadata only. Never fetch the full payload to index a large upload.
public sealed class ZipManifestReader : IZipManifestReader
{
    public async Task<IReadOnlyList<ArchiveManifestItem>> ReadAsync(IRangeObjectStorage storage, string key,
        long size, string kind, string logicalName, long maxExpandedBytes, CancellationToken ct)
    {
        static ushort U16(byte[] b, int p) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p, 2));
        static uint U32(byte[] b, int p) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p, 4));
        static long U64(byte[] b, int p) => checked((long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(p, 8)));
        async Task<byte[]> Read(long offset, long length)
        {
            if (offset < 0 || length < 0 || length > 16 * 1024 * 1024 || offset > size - length)
                throw new InvalidDataException("Invalid ZIP metadata interval.");
            await using var stream = await storage.OpenRangeAsync(key, offset, length, ct);
            var bytes = new byte[checked((int)length)]; await stream.ReadExactlyAsync(bytes, ct);
            if (await stream.ReadAsync(new byte[1], ct) != 0) throw new InvalidDataException("Storage ignored ZIP range.");
            return bytes;
        }
        if (size < 22) throw new InvalidDataException("ZIP payload required.");
        var end = await Read(size - 22, 22);
        if (U32(end, 0) != 0x06054b50 || U16(end, 20) != 0 || U16(end, 4) != 0 || U16(end, 6) != 0
            || U16(end, 8) != U16(end, 10)) throw new InvalidDataException("Invalid ZIP end record.");
        long count = U16(end, 10), directorySize = U32(end, 12), directoryOffset = U32(end, 16), directoryEnd = size - 22;
        if (count == ushort.MaxValue || directorySize == uint.MaxValue || directoryOffset == uint.MaxValue)
        {
            var locator = await Read(size - 42, 20);
            if (U32(locator, 0) != 0x07064b50 || U32(locator, 4) != 0 || U32(locator, 16) != 1) throw new InvalidDataException("Invalid ZIP64 locator.");
            directoryEnd = U64(locator, 8);
            var end64 = await Read(directoryEnd, 56);
            if (U32(end64, 0) != 0x06064b50 || U64(end64, 4) != 44 || directoryEnd + 56 != size - 42
                || U32(end64, 16) != 0 || U32(end64, 20) != 0 || U64(end64, 24) != U64(end64, 32))
                throw new InvalidDataException("Invalid ZIP64 end record.");
            count = U64(end64, 32); directorySize = U64(end64, 40); directoryOffset = U64(end64, 48);
        }
        if (count is < 1 or > 10000 || directorySize is < 46 or > 16 * 1024 * 1024
            || directoryOffset < 0 || directoryOffset > directoryEnd || directorySize != directoryEnd - directoryOffset)
            throw new InvalidDataException("Invalid ZIP directory.");
        var directory = await Read(directoryOffset, directorySize);
        var members = new Dictionary<string, ArchiveManifestItem>(StringComparer.Ordinal);
        var utf8 = new UTF8Encoding(false, true);
        long total = 0, previousEnd = 0; int position = 0, files = 0;
        var intervals = new List<(long Start, long End)>();
        for (var i = 0; i < count; i++)
        {
            if (position > directory.Length - 46 || U32(directory, position) != 0x02014b50) throw new InvalidDataException("Invalid ZIP entry.");
            var flags = U16(directory, position + 8); var method = U16(directory, position + 10);
            var nameLength = U16(directory, position + 28); var extraLength = U16(directory, position + 30); var commentLength = U16(directory, position + 32);
            var next = checked(position + 46 + nameLength + extraLength + commentLength);
            if (next > directory.Length || nameLength is 0 or > 2048 || (flags & 0x2041) != 0 || method is not (0 or 8)
                || U16(directory, position + 34) != 0 || (U32(directory, position + 38) >> 16 & 0xf000) == 0xa000)
                throw new InvalidDataException("Unsupported ZIP member.");
            var name = utf8.GetString(directory, position + 46, nameLength);
            var isDirectory = name.EndsWith('/');
            var path = ZipPackageBuilder.ValidatePath(isDirectory ? name[..^1] : name);
            long compressed = U32(directory, position + 20), original = U32(directory, position + 24), offset = U32(directory, position + 42);
            if (compressed == uint.MaxValue || original == uint.MaxValue || offset == uint.MaxValue)
            {
                var extra = position + 46 + nameLength; var stop = extra + extraLength; var found = false;
                while (extra <= stop - 4)
                {
                    var tag = U16(directory, extra); var length = U16(directory, extra + 2); var extraEnd = extra + 4 + length;
                    if (extraEnd > stop) throw new InvalidDataException("Invalid ZIP64 field.");
                    if (tag == 1)
                    {
                        var cursor = extra + 4;
                        long Take() { if (cursor > extraEnd - 8) throw new InvalidDataException("Truncated ZIP64 sizes."); var n = U64(directory, cursor); cursor += 8; return n; }
                        if (original == uint.MaxValue) original = Take(); if (compressed == uint.MaxValue) compressed = Take(); if (offset == uint.MaxValue) offset = Take();
                        found = true; break;
                    }
                    extra = extraEnd;
                }
                if (!found) throw new InvalidDataException("Missing ZIP64 field.");
            }
            if (original < 0 || compressed < 0 || offset < 0 || original > maxExpandedBytes - total
                || isDirectory && original != 0 || method == 0 && compressed != original
                || !isDirectory && (!UploadFileCommandValidator.IsAllowedExtension(path) || ++files > 1000))
                throw new InvalidDataException("Invalid expanded ZIP size or file type.");
            total += original;
            var local = await Read(offset, 30);
            if (U32(local, 0) != 0x04034b50 || U16(local, 6) != flags || U16(local, 8) != method || U16(local, 26) != nameLength)
                throw new InvalidDataException("ZIP local header mismatch.");
            var localName = await Read(offset + 30, nameLength);
            if (!localName.AsSpan().SequenceEqual(directory.AsSpan(position + 46, nameLength))) throw new InvalidDataException("ZIP filename mismatch.");
            if ((flags & 8) == 0)
            {
                if (U32(local, 14) != U32(directory, position + 16)) throw new InvalidDataException("ZIP CRC metadata mismatch.");
                long localSize = U32(local, 22), localCompressed = U32(local, 18);
                if (localSize == uint.MaxValue || localCompressed == uint.MaxValue)
                {
                    var extra = await Read(offset + 30 + nameLength, U16(local, 28));
                    var at = 0; var found = false;
                    while (at <= extra.Length - 4)
                    {
                        var length = U16(extra, at + 2); var stop = at + 4 + length;
                        if (stop > extra.Length) throw new InvalidDataException("Invalid local ZIP64 extra.");
                        if (U16(extra, at) == 1)
                        {
                            var cursor = at + 4;
                            if (localSize == uint.MaxValue) { if (cursor > stop - 8) throw new InvalidDataException(); localSize = U64(extra, cursor); cursor += 8; }
                            if (localCompressed == uint.MaxValue) { if (cursor > stop - 8) throw new InvalidDataException(); localCompressed = U64(extra, cursor); }
                            found = true; break;
                        }
                        at = stop;
                    }
                    if (!found) throw new InvalidDataException("Missing local ZIP64 size.");
                }
                if (localSize != original || localCompressed != compressed) throw new InvalidDataException("ZIP local sizes differ from directory.");
            }
            var dataOffset = checked(offset + 30 + nameLength + U16(local, 28));
            if (dataOffset > directoryOffset || compressed > directoryOffset - dataOffset) throw new InvalidDataException("ZIP payload out of bounds.");
            intervals.Add((offset, dataOffset + compressed));
            if (!isDirectory && compressed > 0)
            {
                // A ZIP wrapper must not hide executable signatures from the large-file safety check.
                await using var prefix = await storage.OpenRangeAsync(key, dataOffset, Math.Min(compressed, 65536), ct);
                await using Stream decoded = method == 8 ? new DeflateStream(prefix, CompressionMode.Decompress, true) : prefix;
                var head = new byte[checked((int)Math.Min(original, 65536))];
                var read = 0;
                while (read < head.Length)
                {
                    var n = await decoded.ReadAsync(head.AsMemory(read), ct); if (n == 0) break; read += n;
                }
                if (read < head.Length && method == 0 || FileSignatureInspector.Detect(head.AsSpan(0, read), path) is not null)
                    throw new InvalidDataException("Blocked or truncated ZIP member.");
            }
            var slash = path.LastIndexOf('/');
            if (!members.TryAdd(path, new(path, slash < 0 ? "" : path[..slash], slash < 0 ? path : path[(slash + 1)..], isDirectory, original)))
                throw new InvalidDataException("Duplicate ZIP path.");
            position = next;
        }
        if (position != directory.Length) throw new InvalidDataException("Invalid ZIP directory length.");
        if (intervals.Min(x => x.Start) != 0) throw new InvalidDataException("ZIP preambles are unsupported.");
        foreach (var interval in intervals.OrderBy(x => x.Start)) { if (interval.Start < previousEnd) throw new InvalidDataException("Overlapping ZIP members."); previousEnd = interval.End; }
        foreach (var member in members.Values)
            if (member.ParentPath.Length > 0 && (!members.TryGetValue(member.ParentPath, out var parent) || !parent.IsDirectory))
                throw new InvalidDataException("Missing or conflicting ZIP parent.");
        // Extension của file trong ZIP đã được IsAllowedExtension validate ở trên.
        // Tên logic có thể bị auto-rename (vd "a.pdf" → "a (1).pdf"), nên không ép trùng tên.
        // Tải xuống tra member theo PackageFileId, không theo tên.
        if (kind == "file" && (files != 1 || members.Count != 1))
            throw new InvalidDataException("Single ZIP filename mismatch.");
        if (kind == "folder" && (!members.TryGetValue(logicalName, out var root) || !root.IsDirectory
            || members.Keys.Any(path => path != logicalName && !path.StartsWith(logicalName + "/", StringComparison.Ordinal))))
            throw new InvalidDataException("ZIP folder root mismatch.");
        return members.Values.ToArray();
    }
}
