using CleanArchCqrs.Application.Features.Drive.Queries.StorageMoves;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

[Route("api/storage-moves")]
public sealed class StorageMovesController : ApiControllerBase
{
    [HttpGet("folder-gaps")]
    public async Task<IActionResult> FolderGaps(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await Sender.Send(new GetFolderStorageGapsQuery(), ct));
    }
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await Sender.Send(new GetStorageMovesQuery(), ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await Sender.Send(new GetStorageMovesQuery(id), ct);
        return result.Count == 0 ? NotFound() : Ok(result[0]);
    }

    [HttpGet("report")]
    public async Task<IActionResult> Report([FromQuery] Guid resourceId, [FromQuery] bool isFolder,
        [FromQuery] Guid? destinationId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await Sender.Send(new GetStorageMoveReportQuery(resourceId, isFolder, destinationId), ct));
    }
}
