using System.Net;
using System.Net.Http;
using System.Text;
using Azure.Core;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Microsoft.Extensions.Logging;
using Moq;

namespace CleanArchCqrs.Tests.Services.Storage;

public sealed class OneDriveRefreshTokenCredentialTests
{
    private static HttpClient MakeHttpClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler, List<HttpRequestMessage>? captured = null)
        => new(new FakeHandler(handler, captured));

    private static TokenRequestContext Ctx() => new(new[] { "https://graph.microsoft.com/.default" });

    [Fact]
    public async Task GetToken_Uses_Consumers_Endpoint_Exactly_Once()
    {
        var requestUris = new List<string>();
        var requestBodies = new List<string>();
        var callCount = 0;
        var http = MakeHttpClient(async (req, ct) =>
        {
            callCount++;
            requestUris.Add(req.RequestUri!.ToString());
            requestBodies.Add(await req.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"at-1","expires_in":3600}""", Encoding.UTF8, "application/json")
            };
        });

        var sut = new OneDriveRefreshTokenCredential("cid", "secret", "rt", httpClient: http);

        var token = await sut.GetTokenAsync(Ctx(), CancellationToken.None);

        token.Token.Should().Be("at-1");
        callCount.Should().Be(1);
        requestUris.Single().Should().Be("https://login.microsoftonline.com/consumers/oauth2/v2.0/token");

        requestBodies.Single().Should().Contain("scope=offline_access+https%3A%2F%2Fgraph.microsoft.com%2FFiles.ReadWrite+https%3A%2F%2Fgraph.microsoft.com%2FUser.Read");
        requestBodies.Single().Should().NotContain("/common/");
    }

    [Fact]
    public async Task Rotated_RefreshToken_Is_Reported_Once()
    {
        var requestBodies = new List<string>();
        var callCount = 0;
        var http = MakeHttpClient(async (req, ct) =>
        {
            callCount++;
            var body = await req.Content!.ReadAsStringAsync(ct);
            requestBodies.Add(body);
            var respBody = callCount == 1
                ? """{"access_token":"at-1","expires_in":0,"refresh_token":"rt-2"}"""
                : """{"access_token":"at-2","expires_in":3600}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respBody, Encoding.UTF8, "application/json")
            };
        });

        var rotations = new List<string>();
        var sut = new OneDriveRefreshTokenCredential("cid", "secret", "rt-1", httpClient: http,
            onRefreshTokenRotated: (newToken, ct) =>
            {
                rotations.Add(newToken);
                return Task.CompletedTask;
            });

        var first = await sut.GetTokenAsync(Ctx(), CancellationToken.None);
        first.Token.Should().Be("at-1");
        rotations.Should().ContainSingle().Which.Should().Be("rt-2");

        // expires_in = 0 -> cache coi như hết hạn ngay, lần sau phải gọi lại HTTP với token mới.
        var second = await sut.GetTokenAsync(Ctx(), CancellationToken.None);
        second.Token.Should().Be("at-2");

        requestBodies[1].Should().Contain("refresh_token=rt-2");
        rotations.Should().ContainSingle(); // vẫn chỉ báo một lần, không báo lại ở lần làm mới thứ hai
    }

    [Fact]
    public async Task Callback_Failure_Does_Not_Fail_Token_Acquisition()
    {
        var http = MakeHttpClient((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"at-1","expires_in":3600,"refresh_token":"rt-2"}""", Encoding.UTF8, "application/json")
        }));

        var loggerMock = new Mock<ILogger>();

        var sut = new OneDriveRefreshTokenCredential("cid", "secret", "rt-1", httpClient: http, logger: loggerMock.Object,
            onRefreshTokenRotated: (_, _) => throw new InvalidOperationException("boom"));

        var token = await sut.GetTokenAsync(Ctx(), CancellationToken.None);

        token.Token.Should().Be("at-1");

        loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}", typeof(OneDriveReauthRequiredException))]
    [InlineData(HttpStatusCode.Unauthorized, "{\"error\":\"invalid_client\"}", typeof(OneDriveAppConfigException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", typeof(OneDriveTransientAuthException))]
    public async Task Throws_Classified_Exception_On_Error_Response(HttpStatusCode status, string body, Type expected)
    {
        var http = MakeHttpClient((req, ct) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }));

        var sut = new OneDriveRefreshTokenCredential("cid", "secret", "rt", httpClient: http);

        await sut.Invoking(s => s.GetTokenAsync(Ctx(), CancellationToken.None).AsTask())
            .Should().ThrowAsync<Exception>()
            .Where(ex => ex.GetType() == expected);
    }

    [Fact]
    public async Task Throws_Transient_On_HttpRequestException()
    {
        var http = MakeHttpClient((req, ct) => throw new HttpRequestException("network down"));

        var sut = new OneDriveRefreshTokenCredential("cid", "secret", "rt", httpClient: http);

        await sut.Invoking(s => s.GetTokenAsync(Ctx(), CancellationToken.None).AsTask())
            .Should().ThrowAsync<OneDriveTransientAuthException>();
    }

    private sealed class FakeHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler,
        List<HttpRequestMessage>? captured = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            captured?.Add(request);
            return handler(request, cancellationToken);
        }
    }
}
