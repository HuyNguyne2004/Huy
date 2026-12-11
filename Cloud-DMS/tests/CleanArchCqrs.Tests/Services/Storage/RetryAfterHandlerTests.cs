using System.Net;
using System.Net.Http;
using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Services.Storage;

public sealed class RetryAfterHandlerTests
{
    [Fact]
    public async Task Retries_429_Honoring_RetryAfter_Then_Succeeds()
    {
        var callCount = 0;
        var delays = new List<TimeSpan>();

        var inner = new FakeHandler((req, ct) =>
        {
            callCount++;
            if (callCount == 1)
            {
                var resp = new HttpResponseMessage((HttpStatusCode)429);
                resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                return Task.FromResult(resp);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var handler = new RetryAfterHandler(inner, delay: (span, ct) =>
        {
            delays.Add(span);
            return Task.CompletedTask; // test không ngủ thật
        });

        using var client = new HttpClient(handler);
        var response = await client.GetAsync("https://example.test/token");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        callCount.Should().Be(2);
        delays.Should().ContainSingle().Which.Should().Be(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Gives_Up_After_Three_Retries()
    {
        var callCount = 0;
        var inner = new FakeHandler((req, ct) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)503));
        });

        var handler = new RetryAfterHandler(inner, delay: (_, _) => Task.CompletedTask);
        using var client = new HttpClient(handler);

        var response = await client.GetAsync("https://example.test/token");

        response.StatusCode.Should().Be((HttpStatusCode)503);
        callCount.Should().Be(4); // lan dau + toi da 3 lan thu lai
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }
}
