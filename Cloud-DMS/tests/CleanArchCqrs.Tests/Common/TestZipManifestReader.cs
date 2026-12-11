using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Tests.Common;

// Quota/session unit fixtures isolate the manifest dependency. ZipManifestReaderTests uses real bytes/ranges.
public static class TestZipManifestReader
{
    public static IZipManifestReader Create()
    {
        var mock = new Mock<IZipManifestReader>();
        mock.Setup(x => x.ReadAsync(It.IsAny<IRangeObjectStorage>(), It.IsAny<string>(), It.IsAny<long>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IRangeObjectStorage storage, string key, long size, string kind, string name, long max, CancellationToken ct) =>
                (IReadOnlyList<ArchiveManifestItem>)new[] { new ArchiveManifestItem(name, "", name, false, 0) });
        return mock.Object;
    }
}
