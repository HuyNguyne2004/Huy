using CloudDms.Auth.API.Security;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Login;
using CloudDms.Auth.Application.Features.Sessions;
using MediatR;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;
[ApiController, AllowAnonymous, Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(ISender sender, RefreshCookieWriter cookies, PendingCookieWriter pendingCookies, IAntiforgery antiforgery, TimeProvider time) : ControllerBase
{
    [HttpGet("csrf")]
    public IActionResult Csrf() => Ok(new { requestToken = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    [HttpPost("login"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Login(LoginCommand command, CancellationToken ct)
    {
        var result = await sender.Send(command, ct);
        if (!result.IsCompleted)
        {
            pendingCookies.Write(Response, result.PendingToken!, time.GetUtcNow().AddMinutes(5));
            return StatusCode(202);
        }
        return Write(result.Tokens!);
    }
    [HttpPost("login/2fa"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> LoginTwoFactor([FromBody] TwoFactorRequest body, CancellationToken ct)
    {
        var pending = Request.Cookies[PendingCookieWriter.Name];
        pendingCookies.Clear(Response);
        return Write(await sender.Send(new VerifyTwoFactorCommand(pending ?? string.Empty, body.TotpCode ?? string.Empty), ct));
    }
    [HttpPost("refresh"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        var refresh = Request.Cookies[RefreshCookieWriter.Name];
        return Write(await sender.Send(new RefreshSessionCommand(refresh), ct));
    }
    [HttpPost("logout"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var refresh = Request.Cookies[RefreshCookieWriter.Name];
        await sender.Send(new LogoutSessionCommand(refresh), ct);
        cookies.Clear(Response); return NoContent();
    }
    private IActionResult Write(SessionTokens tokens)
    {
        cookies.Write(Response, tokens);
        return Ok(new { accessToken = tokens.Access.AccessToken, expiresAt = tokens.Access.ExpiresAt, userId = tokens.UserId });
    }
}
// Minimal request body for POST /api/auth/login/2fa.
public sealed class TwoFactorRequest { public string? TotpCode { get; set; } }
