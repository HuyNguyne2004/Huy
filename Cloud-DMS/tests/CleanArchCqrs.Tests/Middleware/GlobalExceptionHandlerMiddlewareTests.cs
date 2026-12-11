using System.Text.Json;
using CleanArchCqrs.API.Middleware;
using CleanArchCqrs.Application.Common.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CleanArchCqrs.Tests.Middleware;

/// <summary>
/// Unit tests for GlobalExceptionHandlerMiddleware exception-to-status-code mapping.
/// </summary>
public sealed class GlobalExceptionHandlerMiddlewareTests
{
    private static async Task<(int StatusCode, string Body)> InvokeWithException(Exception ex)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new System.IO.MemoryStream();
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw ex,
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        var body = await new System.IO.StreamReader(context.Response.Body).ReadToEndAsync();
        return (context.Response.StatusCode, body);
    }

    [Fact]
    public async Task AuthIdentityCallException_Maps_To_422()
    {
        var (status, body) = await InvokeWithException(new AuthIdentityCallException("identity_no_password"));

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("identity_no_password", doc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Reauth_Maps_To_409_With_Code_STORAGE_RECONNECT_REQUIRED()
    {
        var (status, body) = await InvokeWithException(new OneDriveReauthRequiredException("refresh_token_revoked"));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("STORAGE_RECONNECT_REQUIRED", doc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AppConfig_Maps_To_503_With_Code_STORAGE_APP_CONFIG_INVALID()
    {
        var (status, body) = await InvokeWithException(new OneDriveAppConfigException("invalid_client_secret"));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("STORAGE_APP_CONFIG_INVALID", doc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Transient_Maps_To_503_With_RetryAfter_Header()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new System.IO.MemoryStream();
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw new OneDriveTransientAuthException(TimeSpan.FromSeconds(30)),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("30", context.Response.Headers["Retry-After"].ToString());
    }

    [Fact]
    public async Task Unknown_Maps_To_503_With_Code()
    {
        var (status, body) = await InvokeWithException(new OneDriveUnknownAuthException(451));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("STORAGE_UNKNOWN_ERROR", doc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task PathTooLong_Maps_To_400()
    {
        var (status, _) = await InvokeWithException(new OneDrivePathTooLongException(450));

        Assert.Equal(StatusCodes.Status400BadRequest, status);
    }

    [Fact]
    public async Task Body_Does_Not_Contain_Exception_Message_Of_Inner_Http_Error()
    {
        var leakedText = "InvalidAuthenticationToken: CompactToken parsing failed with error code: 80049217 from Microsoft Graph response body";
        var innerHttpError = new InvalidOperationException(leakedText);
        var wrapped = new OneDriveReauthRequiredException("refresh_token_revoked");
        // simulate the real call stack: Find() walks InnerException chain, but the
        // OneDriveAuthException itself is the one thrown with the raw error as inner.
        var withInner = new AggregateException(wrapped, innerHttpError);

        var (status, body) = await InvokeWithException(withInner);

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.DoesNotContain(leakedText, body);
        Assert.DoesNotContain("80049217", body);
    }

    [Fact]
    public async Task Other_Exceptions_Still_Map_To_500()
    {
        var (status, _) = await InvokeWithException(new Exception("boom"));

        Assert.Equal(StatusCodes.Status500InternalServerError, status);
    }
}
