using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CleanArchCqrs.API.Controllers;

[ApiController, Authorize, Route("api/files")]
public sealed class ArchiveUpdatesController(ISender sender) : ControllerBase
{
    [HttpGet("{id:guid}/archive/upload-context"), Authorize(Policy = "file.read")]
    public async Task<ActionResult> Context(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(await sender.Send(new GetArchiveUploadContext(id), ct)); }
        catch (ArchiveUpdateConflictException) { return Conflict(new { code = "VERSION_CONFLICT" }); }
    }

    [HttpPost("{id:guid}/archive/files"), Authorize(Policy = "file.upload"), EnableRateLimiting("upload")]
    [RequestSizeLimit(270L * 1024 * 1024 * 1024), RequestFormLimits(MultipartBodyLengthLimit = 270L * 1024 * 1024 * 1024, ValueCountLimit = 12000)]
    public async Task<ActionResult> Add(Guid id, [FromForm] long expectedVersion, [FromForm] string? path,
        [FromForm] List<IFormFile>? files, [FromForm] List<string>? relativePaths,
        [FromForm] List<string>? directories, [FromForm] string conflict = "keepBoth", CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        files ??= new(); relativePaths ??= new();
        if (files.Count > 1000 || relativePaths.Count != files.Count || (directories?.Count ?? 0) > 2000)
            return BadRequest(new { code = "INVALID_PACKAGE" });
        try
        {
            var status = await sender.Send(new AddArchiveFiles(id, expectedVersion, path ?? "", conflict,
                Request.Headers["Idempotency-Key"].ToString(), files.Select((f, i) =>
                    new ArchiveSource(relativePaths[i], f.OpenReadStream, f.Length)).ToArray(), directories ?? new()), ct);
            return Accepted($"/api/files/archive-updates/{status.Id}", status);
        }
        catch (ArchiveUpdateConflictException) { return Conflict(new { code = "VERSION_CONFLICT" }); }
        catch (UploadQuotaExceededException) { return Conflict(new { code = "QUOTA_EXCEEDED" }); }
        catch (ArgumentException) { return BadRequest(new { code = "INVALID_PACKAGE" }); }
        catch (InvalidDataException) { return BadRequest(new { code = "INVALID_PACKAGE" }); }
    }

    [HttpGet("archive-updates/{id:guid}")]
    public async Task<ActionResult> Status(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var status = await sender.Send(new GetArchiveUpdateStatus(id), ct);
        return status is null ? NotFound() : Ok(status);
    }

    [HttpDelete("archive-updates/{id:guid}"), Authorize(Policy = "file.upload")]
    public async Task<ActionResult> Cancel(Guid id, CancellationToken ct) =>
        await sender.Send(new CancelArchiveUpdate(id), ct) ? NoContent() : NotFound();
}
