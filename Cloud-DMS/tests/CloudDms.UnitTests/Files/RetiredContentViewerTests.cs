using CleanArchCqrs.API.Controllers;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileReadAccess;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace CloudDms.UnitTests.Files;

public sealed class RetiredContentViewerTests
{
    [Fact]
    public void OldPreviewAndTextRoutesReturnGone()
    {
        var result = Assert.IsType<ObjectResult>(new FilesController().RetiredContentViewer(Guid.NewGuid()));
        Assert.Equal(410, result.StatusCode);
    }

    [Theory]
    [InlineData("inline")]
    [InlineData("stream")]
    public async Task ReadAccessCannotIssueInlineOrPlaybackUrls(string purpose)
    {
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(new(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid()));
        var signer = new Mock<IObjectReadUrlService>(MockBehavior.Strict);
        var handler = new GetFileReadAccessQueryHandler(resolver.Object, Mock.Of<IFileAccessService>(),
            Mock.Of<IApplicationDbContext>(), signer.Object, null!);
        Assert.True((await handler.Handle(new(Guid.NewGuid(), purpose), default)).IsFailure);
        signer.VerifyNoOtherCalls();
    }
}
