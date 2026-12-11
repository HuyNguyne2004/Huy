using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Users.Commands.UpdateMe;
using CleanArchCqrs.Application.Users.Queries.GetMe;
using CleanArchCqrs.Application.Users.Queries.GetMeSecurityStatus;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
[Route("api/me")]
[Authorize]
public sealed class MeController(ICurrentUserService currentUser, IAuthIdentityClient authClient) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<MeDto>> GetMe(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetMeQuery(), cancellationToken);
        if (result is null)
            return Unauthorized();
        return Ok(result);
    }

    [HttpPut]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateMeCommand command, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(command, cancellationToken);
        if (result.IsFailure)
            return BadRequest(result.Errors);
        return NoContent();
    }

    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    [HttpPost("password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        if (userId is null)
            return Unauthorized();
        try
        {
            await authClient.CallAsync<object>(
                "change-password",
                new { userId = userId.Value, request.CurrentPassword, request.NewPassword },
                cancellationToken);
            return NoContent();
        }
        catch (AuthIdentityCallException ex)
        {
            return BadRequest(new { error = ex.ErrorCode });
        }
    }

    [HttpPost("2fa/enroll")]
    public async Task<IActionResult> TwoFactorEnroll(CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        if (userId is null)
            return Unauthorized();
        var result = await authClient.CallAsync<object>($"{userId}/2fa/enroll", new { }, cancellationToken);
        return Ok(result);
    }

    public sealed record TwoFactorCodeRequest(string Code);

    [HttpPost("2fa/confirm")]
    public async Task<IActionResult> TwoFactorConfirm([FromBody] TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        if (userId is null)
            return Unauthorized();
        try
        {
            var result = await authClient.CallAsync<object>($"{userId}/2fa/confirm", new { request.Code }, cancellationToken);
            return Ok(result);
        }
        catch (AuthIdentityCallException ex)
        {
            return BadRequest(new { error = ex.ErrorCode });
        }
    }

    [HttpDelete("2fa")]
    public async Task<IActionResult> TwoFactorDisable([FromBody] TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        if (userId is null)
            return Unauthorized();
        try
        {
            var result = await authClient.CallAsync<object>($"{userId}/2fa/disable", new { request.Code }, cancellationToken);
            return Ok(result);
        }
        catch (AuthIdentityCallException ex)
        {
            return BadRequest(new { error = ex.ErrorCode });
        }
    }

    [HttpGet("security")]
    public async Task<ActionResult<MeSecurityStatusDto>> GetSecurity(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetMeSecurityStatusQuery(), cancellationToken);
        if (result is null)
            return Unauthorized();
        return Ok(result);
    }
}
