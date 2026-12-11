using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Services.Storage;

public class MinioBufferServiceConfigTests
{
    private static MinioBufferService Create(string endpoint) =>
        new(Options.Create(new MinioBufferOptions { Enabled = true, Endpoint = endpoint, Bucket = "b" }),
            Mock.Of<IApplicationDbContext>());

    [Fact]
    public void BlankEndpoint_DoesNotThrow_AndIsDisabled()
    {
        Assert.False(Create("").IsEnabled);
        Assert.False(Create("  ").IsEnabled);
    }

    [Fact]
    public void ConfiguredEndpoint_IsEnabled() => Assert.True(Create("http://minio:9000").IsEnabled);
}
