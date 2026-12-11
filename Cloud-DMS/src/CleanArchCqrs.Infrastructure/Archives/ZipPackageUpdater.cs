using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Archives;

public sealed class ZipPackageUpdater(IZipRangeExtractor extractor) : IZipPackageUpdater
{
    public Task<BuiltArchive> BuildAdditionsAsync(IReadOnlyList<ArchiveSource> sources,
        IReadOnlyList<string> directories, long maxBytes, CancellationToken ct) =>
        new ZipPackageBuilder().BuildBoundedAsync(sources, directories, false, maxBytes, ct);

    public async Task<BuiltArchive> MergeAsync(IRangeObjectStorage storage, string originalKey, long originalSize,
        IReadOnlyList<ArchiveManifestItem> original, string additionKey, long additionSize,
        IReadOnlyList<ArchiveManifestItem> additions, string targetPath, string conflict,
        long maxBytes, CancellationToken ct)
    {
        if (conflict is not ("keepBoth" or "skip" or "replace")) throw new ArgumentException("Invalid conflict policy.");
        targetPath = targetPath == "" ? "" : ZipPackageBuilder.ValidatePath(targetPath);
        if (targetPath != "" && !original.Any(x => x.Path == targetPath && x.IsDirectory))
            throw new ArgumentException("Destination directory does not exist.");
        // Validate the complete directory before rebuilding, including entries not
        // selected by any individual extractor. Never silently discard an unindexed entry.
        var reader = new ZipManifestReader();
        foreach (var package in new[] { (Key: originalKey, Size: originalSize, Manifest: original),
            (Key: additionKey, Size: additionSize, Manifest: additions) })
        {
            var actual = await reader.ReadAsync(storage, package.Key, package.Size, "batch", "", maxBytes, ct);
            if (!actual.OrderBy(x => x.Path, StringComparer.Ordinal).SequenceEqual(package.Manifest.OrderBy(x => x.Path, StringComparer.Ordinal)))
                throw new InvalidDataException("ZIP contents do not match the indexed manifest.");
        }
        var result = new Dictionary<string, (ArchiveManifestItem Item, string Key, long Size, string Source)>(StringComparer.Ordinal);
        foreach (var item in original)
        {
            ZipPackageBuilder.ValidatePath(item.Path);
            if (!result.TryAdd(item.Path, (item, originalKey, originalSize, item.Path)))
                throw new InvalidDataException("Duplicate existing path.");
        }
        // Directories merge by path. File conflicts are resolved independently in each directory.
        foreach (var item in additions.OrderByDescending(x => x.IsDirectory))
        {
            var path = ZipPackageBuilder.ValidatePath(targetPath == "" ? item.Path : targetPath + "/" + item.Path);
            if (result.TryGetValue(path, out var found))
            {
                if (found.Item.IsDirectory != item.IsDirectory) throw new ArgumentException("A file conflicts with a directory.");
                if (item.IsDirectory || conflict == "skip") continue;
                if (conflict == "keepBoth")
                {
                    var extension = Path.GetExtension(path);
                    var stem = extension.Length == 0 ? path : path[..^extension.Length];
                    var number = 1;
                    do { path = ZipPackageBuilder.ValidatePath($"{stem} ({number++}){extension}"); } while (result.ContainsKey(path)
                        || additions.Any(x => (targetPath == "" ? x.Path : targetPath + "/" + x.Path) == path));
                }
            }
            var slash = path.LastIndexOf('/');
            var mapped = item with { Path = path, ParentPath = slash < 0 ? "" : path[..slash], Name = path[(slash + 1)..] };
            result[path] = (mapped, additionKey, additionSize, item.Path);
        }
        if (result.Count > 10000 || result.Values.Count(x => !x.Item.IsDirectory) > ZipPackageBuilder.MaxFiles)
            throw new ArgumentException("Package has too many members.");
        // Fail before allocating disk when the expanded workload is outside the configured budget.
        if (result.Values.Sum(x => x.Item.SizeBytes) > maxBytes) throw new ArgumentException("Package exceeds the configured expanded size limit.");
        var output = new FileStream(Path.Combine(Path.GetTempPath(), $"dms-update-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true, Encoding.UTF8))
            {
                var buffer = new byte[81920];
                foreach (var entry in result.Values.OrderBy(x => x.Item.Path, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    var member = entry.Item;
                    if (member.IsDirectory) { zip.CreateEntry(member.Path + "/", CompressionLevel.NoCompression); continue; }
                    var next = zip.CreateEntry(member.Path, CompressionLevel.Fastest);
                    await using var source = await extractor.OpenEntryAsync(storage, entry.Key, entry.Size, entry.Source, member.SizeBytes, ct);
                    await using var sink = next.Open();
                    long copied = 0;
                    int count;
                    while ((count = await source.ReadAsync(buffer, ct)) != 0)
                    {
                        copied = checked(copied + count);
                        if (copied > member.SizeBytes) throw new InvalidDataException("ZIP member size mismatch.");
                        await sink.WriteAsync(buffer.AsMemory(0, count), ct);
                        if (output.Position > maxBytes) throw new ArgumentException("ZIP exceeds the configured size limit.");
                    }
                    if (copied != member.SizeBytes) throw new InvalidDataException("ZIP member size mismatch.");
                }
            }
            if (output.Length > maxBytes) throw new ArgumentException("ZIP exceeds the configured size limit.");
            output.Position = 0;
            return new(output, result.Values.Select(x => x.Item).OrderBy(x => x.Path, StringComparer.Ordinal).ToArray());
        }
        catch { await output.DisposeAsync(); throw; }
    }
}
