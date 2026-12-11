using CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;
using CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.MoveFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.PurgeFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.RestoreFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.TrashFolder;
using CleanArchCqrs.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;
using CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Models;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
[Authorize]
[Route("api/folders")]
public class FoldersController : ApiControllerBase
{
    [HttpPost("ensure-drive-storage")]
    public async Task<IActionResult> EnsureDriveStorage([FromQuery] string drive = "personal", [FromQuery] Guid? departmentId = null,
        [FromQuery] int page = 1, CancellationToken ct = default)
    {
        if (!DriveScopeParser.TryParse(drive, out var kind)) return BadRequest();
        return Ok(new { processed = await Sender.Send(new CleanArchCqrs.Application.Features.Drive.Queries.StorageMoves
            .EnsureDriveFolderStorageCommand(kind, departmentId, page), ct) });
    }
    [HttpPost("{id:guid}/ensure-storage")]
    public async Task<IActionResult> EnsureStorage(Guid id, CancellationToken ct)
    {
        await Sender.Send(new CleanArchCqrs.Application.Features.Drive.Queries.StorageMoves.EnsureFolderStorageCommand(id), ct);
        return NoContent();
    }
    public sealed record ShareFolderRequest(string Email, string Role = "Viewer", DateTimeOffset? ExpiresAt = null);

    [HttpGet("{id:guid}/shares")]
    public Task<ActionResult> GetShares(Guid id, CancellationToken ct) =>
        ReadSharing(() => Sender.Send(new GetFileSharesQuery(id, Folder: true), ct));

    [HttpGet("{id:guid}/share-candidates")]
    [EnableRateLimiting("share-candidates")]
    public Task<ActionResult> GetShareCandidates(Guid id, [FromQuery] string? q, CancellationToken ct) =>
        ReadSharing(() => Sender.Send(new GetShareCandidatesQuery(id, q, Folder: true), ct));

    [HttpPost("{id:guid}/share")]
    public Task<ActionResult> Share(Guid id, ShareFolderRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        FileMutationHttpResult.ExecuteAsync(() => Sender.Send(new ShareFolderCommand(id, request.Email, request.Role,
            request.ExpiresAt, null, key ?? Guid.NewGuid().ToString("N")), ct));

    [HttpDelete("{id:guid}/share/{recipientId:guid}")]
    public Task<ActionResult> RevokeShare(Guid id, Guid recipientId, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        FileMutationHttpResult.ExecuteAsync(() => Sender.Send(new ShareFolderCommand(id, null, "Viewer", null,
            recipientId, key ?? Guid.NewGuid().ToString("N")), ct));

    private async Task<ActionResult> ReadSharing<T>(Func<Task<Result<T>>> read)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await read();
            return result.Error == CleanArchCqrs.Application.Common.Authorization.FileSharingPolicy.TenantAdminExcluded
                ? StatusCode(403, result) : HandleResult(result);
        }
        catch (AuthorizationChangedException) { return StatusCode(403, new { error = "Không có quyền quản lý chia sẻ thư mục." }); }
    }

    public sealed record CreateFolderRequest(string Name, Guid? ParentId, string? Drive, Guid? DepartmentId);
    public sealed record RenameFolderRequest(string Name);
    public sealed record MoveFolderRequest(Guid? TargetParentFolderId);

    [HttpPost]
    public async Task<IActionResult> CreateFolder([FromBody] CreateFolderRequest request, CancellationToken ct)
    {
        DriveKind drive;
        if (request.ParentId.HasValue)
        {
            // Drive will be inferred from parent in handler
            drive = DriveKind.Personal; // placeholder; handler overrides
        }
        else if (string.IsNullOrEmpty(request.Drive))
        {
            drive = DriveKind.Personal;
        }
        else if (!DriveScopeParser.TryParse(request.Drive, out drive))
        {
            return BadRequest(new { message = "Drive không hợp lệ." });
        }

        var result = await Sender.Send(new CreateFolderCommand(
            request.Name, request.ParentId, drive, request.DepartmentId), ct);
        return HandleResult(result);
    }

    [HttpPatch("{id:guid}/name")]
    public async Task<IActionResult> RenameFolder(Guid id, [FromBody] RenameFolderRequest request, CancellationToken ct)
    {
        var result = await Sender.Send(new RenameFolderCommand(id, request.Name), ct);
        return HandleResult(result);
    }

    [HttpPost("{id:guid}/move")]
    public async Task<IActionResult> MoveFolder(Guid id, [FromBody] MoveFolderRequest request, CancellationToken ct, [FromHeader(Name = "Idempotency-Key")] string? key = null)
    {
        var result = await Sender.Send(new MoveFolderCommand(id, request.TargetParentFolderId, key), ct);
        return HandleResult(result);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> TrashFolder(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new TrashFolderCommand(id), ct);
        return HandleResult(result);
    }

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> RestoreFolder(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new RestoreFolderCommand(id), ct);
        return HandleResult(result);
    }

    [HttpDelete("{id:guid}/purge")]
    public async Task<IActionResult> PurgeFolder(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new PurgeFolderCommand(id), ct);
        return HandleResult(result);
    }

    [HttpPost("{id:guid}/confirm-handover")]
    public async Task<IActionResult> ConfirmHandoverReceipt(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new ConfirmHandoverReceiptCommand(id), ct);
        return HandleResult(result);
    }
}
