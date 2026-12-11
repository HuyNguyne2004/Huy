using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Infrastructure.Auth;

namespace CleanArchCqrs.Tests.Auth;

/// <summary>
/// Unit tests for AuthIdentityClient.CallAsync: deserializes response body,
/// maps 4xx to AuthIdentityCallException, maps 5xx/transient to SecurityUnavailableException,
/// and does NOT fall back to IsApplied on transient failure (unlike MutateAsync).
/// </summary>
public sealed class AuthIdentitySyncClientTests
{
    private sealed record DummyResponse(string Name, int Count);

    private static AuthIdentityClient BuildClient(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://localhost:7443/") };
        return new AuthIdentityClient(http);
    }

    [Fact]
    public async Task CallAsync_ReturnsDeserializedResponseBody()
    {
        var expected = new DummyResponse("test", 42);
        var handler = new StubHandler(HttpStatusCode.OK, JsonSerializer.Serialize(expected));
        using var client = BuildClient(handler);

        var result = await client.CallAsync<DummyResponse>("some-path", new { }, CancellationToken.None);

        Assert.Equal("test", result.Name);
        Assert.Equal(42, result.Count);
    }

    [Fact]
    public async Task CallAsync_DoesNotCallIsApplied_OnTransientFailure()
    {
        // Handler throws HttpRequestException (network-level transient failure).
        // Unlike MutateAsync, CallAsync must NOT call internal/identities/operations/*.
        var handler = new ThrowingHandler(new HttpRequestException("network error"));
        using var client = BuildClient(handler);

        await Assert.ThrowsAsync<SecurityUnavailableException>(
            () => client.CallAsync<DummyResponse>("some-path", new { }, CancellationToken.None));

        // Verify no GET to IsApplied endpoint was attempted.
        Assert.DoesNotContain(handler.RequestedPaths, p => p.Contains("operations/"));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(409)]
    [InlineData(500)]
    public async Task CallAsync_MapsErrorStatusToTypedException(int status)
    {
        var code = (HttpStatusCode)status;
        bool is4xx = status is >= 400 and < 500;

        var body = JsonSerializer.Serialize(new { error = "TEST_ERROR_CODE" });
        var handler = new StubHandler(code, body);
        using var client = BuildClient(handler);

        if (is4xx)
        {
            var ex = await Assert.ThrowsAsync<AuthIdentityCallException>(
                () => client.CallAsync<DummyResponse>("some-path", new { }, CancellationToken.None));
            Assert.Equal("TEST_ERROR_CODE", ex.ErrorCode);
        }
        else
        {
            await Assert.ThrowsAsync<SecurityUnavailableException>(
                () => client.CallAsync<DummyResponse>("some-path", new { }, CancellationToken.None));
        }
    }

    [Fact]
    public async Task CallAsync_204NoContent_ReturnsDefault()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent, string.Empty);
        using var client = BuildClient(handler);

        // Should not throw even though body is empty.
        var result = await client.CallAsync<DummyResponse>("some-path", new { }, CancellationToken.None);
        Assert.Null(result);
    }

    // ---------------------------------------------------------------------------
    // Minimal test doubles
    // ---------------------------------------------------------------------------

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }

    private sealed class ThrowingHandler(Exception toThrow) : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestedPaths.Add(request.RequestUri?.PathAndQuery ?? "");
            throw toThrow;
        }
    }
}
