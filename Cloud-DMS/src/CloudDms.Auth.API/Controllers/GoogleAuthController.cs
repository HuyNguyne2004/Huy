using CloudDms.Auth.API.Security;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Google;
using CloudDms.Auth.Application.Features.Login;
using CloudDms.Auth.Infrastructure.Google;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
namespace CloudDms.Auth.API.Controllers;
[ApiController, AllowAnonymous, Route("api/auth/google")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GoogleAuthController(ISender sender, RefreshCookieWriter refresh, PendingCookieWriter pending, GoogleOidcOptions options, IAccessTokenValidator tokenValidator, TimeProvider time, ILogger<GoogleAuthController> logger) : ControllerBase
{
    public const string CorrelationName = "__Host-google-correlation";
    private static CookieOptions Cookie() => new() { Secure = true, HttpOnly = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromMinutes(5), IsEssential = true };

    [HttpGet("start")]
    public async Task<IActionResult> Start([FromQuery] string? mode, [FromQuery] string? invitation, CancellationToken ct)
    {
        var loginMode = mode?.ToLowerInvariant() switch
        {
            "link" => GoogleLoginMode.Link,
            "invitation" => GoogleLoginMode.Invitation,
            _ => GoogleLoginMode.Login
        };
        GoogleStartResult result;
        if (loginMode == GoogleLoginMode.Link)
        {
            var userId = ExtractUserId();
            if (userId == Guid.Empty) return Unauthorized();
            result = await sender.Send(new StartGoogleLinkCommand(userId), ct);
        }
        else
        {
            result = await sender.Send(new StartGoogleLoginQuery(loginMode, invitation), ct);
        }
        Response.Cookies.Append(CorrelationName, result.CorrelationCookie, Cookie());
        return Redirect(result.AuthorizationUrl);
    }

    [HttpGet("callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, CancellationToken ct)
    {
        var correlation = Request.Cookies[CorrelationName];
        Response.Cookies.Delete(CorrelationName, Cookie());
        LoginResult result;
        // shortcut: mode=link va mode=invitation that bai cung ve "/?error=...", nhung App.tsx render portal
        // (khong phai LoginPage) cho nguoi da dang nhap nen banner khong hien. Nang cap khi co route rieng cho hai mode nay.
        try
        {
            result = await sender.Send(new CompleteGoogleLoginCommand(code ?? "", state ?? "", correlation ?? ""), ct);
        }
        catch (Exception ex)
        {
            var errorOrigin = new Uri(options.FrontendCallback).GetLeftPart(UriPartial.Authority);
            string errorCode;
            if (ex is InvalidLoginException)
            {
                logger.LogWarning(ex, "Google login rejected: {Method} {Path}", Request.Method, Request.Path);
                errorCode = "google_not_provisioned";
            }
            else if (ex is LoginLockedException)
            {
                logger.LogWarning(ex, "Google login locked: {Method} {Path}", Request.Method, Request.Path);
                errorCode = "auth_unavailable";
            }
            else
            {
                logger.LogError(ex, "Google login error: {Method} {Path}", Request.Method, Request.Path);
                errorCode = "auth_unavailable";
            }
            return Redirect(errorOrigin + "/?error=" + errorCode);
        }
        if (!result.IsCompleted)
        {
            pending.Write(Response, result.PendingToken!, time.GetUtcNow().AddMinutes(5));
            // pendingToken stays in cookie only; redirect to 2FA input page without any token in URL.
            return Redirect(options.FrontendCallback.TrimEnd('/') + "/2fa");
        }
        refresh.Write(Response, result.Tokens!);
        return Redirect(options.FrontendCallback);
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var userId = ExtractUserId();
        if (userId == Guid.Empty) return Unauthorized();
        var status = await sender.Send(new GetGoogleLinkStatusQuery(userId), ct);
        return Ok(new { linked = status.Linked, email = status.Email });
    }

    private Guid ExtractUserId()
    {
        var auth = Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Guid.Empty;
        var token = auth["Bearer ".Length..].Trim();
        return tokenValidator.Validate(token) ?? Guid.Empty;
    }
}
