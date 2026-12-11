using System.Net;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Services.Storage;

public sealed class OneDriveAuthErrorClassifierTests
{
    [Theory]
    [InlineData(400, "{\"error\":\"invalid_grant\"}", null, typeof(OneDriveReauthRequiredException))]
    [InlineData(400, "{\"error\":\"interaction_required\"}", null, typeof(OneDriveReauthRequiredException))]
    [InlineData(401, "{\"error\":\"invalid_client\"}", null, typeof(OneDriveAppConfigException))]
    [InlineData(400, "{\"error\":\"unauthorized_client\"}", null, typeof(OneDriveAppConfigException))]
    [InlineData(429, null, 30, typeof(OneDriveTransientAuthException))]
    [InlineData(503, "", null, typeof(OneDriveTransientAuthException))]
    [InlineData(400, "<html>", null, typeof(OneDriveUnknownAuthException))]
    [InlineData(400, "{\"error\":\"weird\"}", null, typeof(OneDriveUnknownAuthException))]
    [InlineData(400, "", null, typeof(OneDriveUnknownAuthException))]
    [InlineData(400, "{\"x\":1}", null, typeof(OneDriveUnknownAuthException))]
    [InlineData(400, "{\"error\":42}", null, typeof(OneDriveUnknownAuthException))]
    [InlineData(400, null, null, typeof(OneDriveUnknownAuthException))]
    public void Classify_Maps_ErrorCode_To_Exception_Type(int status, string? body, int? retryAfterSeconds, Type expected)
    {
        var retryAfter = retryAfterSeconds is null ? (TimeSpan?)null : TimeSpan.FromSeconds(retryAfterSeconds.Value);

        var ex = OneDriveAuthErrorClassifier.Classify((HttpStatusCode)status, body, retryAfter);

        ex.Should().BeOfType(expected);
    }

    [Fact]
    public void Classify_Transient_Carries_RetryAfter()
    {
        var ex = OneDriveAuthErrorClassifier.Classify(HttpStatusCode.TooManyRequests, null, TimeSpan.FromSeconds(30));

        ex.Should().BeOfType<OneDriveTransientAuthException>()
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Message_Never_Contains_Response_Body()
    {
        const string body = "{\"error\":\"invalid_grant\",\"error_description\":\"SECRET-XYZ\"}";

        var ex = OneDriveAuthErrorClassifier.Classify(HttpStatusCode.BadRequest, body, null);

        ex.Message.Should().NotContain("SECRET-XYZ");
    }

    [Fact]
    public void Find_Unwraps_InnerException_And_AggregateException()
    {
        var typed = new OneDriveReauthRequiredException("invalid_grant");

        OneDriveAuthException.Find(new InvalidOperationException("outer", typed)).Should().BeSameAs(typed);
        OneDriveAuthException.Find(new AggregateException(new Exception("other"), typed)).Should().BeSameAs(typed);
        OneDriveAuthException.Find(new InvalidOperationException("outer", new AggregateException(typed))).Should().BeSameAs(typed);
        OneDriveAuthException.Find(new InvalidOperationException("no auth error")).Should().BeNull();
    }
}
