using System.Text.Json;
using System.Text.Json.Serialization;
using CleanArchCqrs.Application.Features.Files.AiChat.Commands;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Application.Features.Files.AiChat.Queries;
using CleanArchCqrs.Application.Features.Files.AiChat.Services;
using CleanArchCqrs.Application.Features.Files.AiChat.Threads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CleanArchCqrs.API.Controllers;

[Authorize(Policy = "file.read")]
[Route("api/ai")]
public class AiChatController(AiNotebookStreamService streamService) : ApiControllerBase
{
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public sealed record CreateNotebookRequest(string Name, IReadOnlyList<AiNotebookSourceInput>? InitialSources = null);
    public sealed record RenameNotebookRequest(string Name);
    public sealed record AddSourcesRequest(IReadOnlyList<AiNotebookSourceInput> Sources);
    public sealed record CreateThreadRequest(string? Title = null);
    public sealed record StreamChatRequest(Guid? ThreadId, string Message);

    [HttpGet("notebooks")]
    public async Task<ActionResult<IReadOnlyList<AiNotebookDto>>> GetNotebooks(CancellationToken ct)
    {
        return Ok(await Sender.Send(new GetAiNotebooksQuery(), ct));
    }

    [HttpPost("notebooks")]
    public async Task<ActionResult<AiNotebookDto>> CreateNotebook([FromBody] CreateNotebookRequest request, CancellationToken ct)
    {
        var dto = await Sender.Send(new CreateAiNotebookCommand(request.Name, request.InitialSources), ct);
        return CreatedAtAction(nameof(GetNotebooks), new { notebookId = dto.Id }, dto);
    }

    [HttpPatch("notebooks/{notebookId:guid}")]
    public async Task<ActionResult<AiNotebookDto>> RenameNotebook(Guid notebookId, [FromBody] RenameNotebookRequest request, CancellationToken ct)
    {
        return Ok(await Sender.Send(new RenameAiNotebookCommand(notebookId, request.Name), ct));
    }

    [HttpDelete("notebooks/{notebookId:guid}")]
    public async Task<IActionResult> DeleteNotebook(Guid notebookId, CancellationToken ct)
    {
        await Sender.Send(new DeleteAiNotebookCommand(notebookId), ct);
        return NoContent();
    }

    [HttpGet("notebooks/{notebookId:guid}/sources")]
    public async Task<ActionResult<IReadOnlyList<AiNotebookSourceDto>>> GetSources(Guid notebookId, CancellationToken ct)
    {
        return Ok(await Sender.Send(new GetAiNotebookSourcesQuery(notebookId), ct));
    }

    [HttpPost("notebooks/{notebookId:guid}/sources")]
    public async Task<ActionResult<IReadOnlyList<AiNotebookSourceDto>>> AddSources(
        Guid notebookId,
        [FromBody] AddSourcesRequest request,
        CancellationToken ct)
    {
        return Ok(await Sender.Send(new AddNotebookSourcesCommand(notebookId, request.Sources), ct));
    }

    [HttpDelete("notebooks/{notebookId:guid}/sources/{sourceId:guid}")]
    public async Task<IActionResult> RemoveSource(Guid notebookId, Guid sourceId, CancellationToken ct)
    {
        await Sender.Send(new RemoveNotebookSourceCommand(notebookId, sourceId), ct);
        return NoContent();
    }

    [HttpGet("notebooks/{notebookId:guid}/threads")]
    public async Task<ActionResult<IReadOnlyList<AiThreadDto>>> GetThreads(Guid notebookId, CancellationToken ct)
    {
        return Ok(await Sender.Send(new GetAiThreadsQuery(notebookId), ct));
    }

    [HttpPost("notebooks/{notebookId:guid}/threads")]
    public async Task<ActionResult<AiThreadDto>> CreateThread(
        Guid notebookId,
        [FromBody] CreateThreadRequest? request,
        CancellationToken ct)
    {
        var dto = await Sender.Send(new CreateAiThreadCommand(notebookId, request?.Title), ct);
        return Ok(dto);
    }

    [HttpDelete("notebooks/{notebookId:guid}/threads/{threadId:guid}")]
    public async Task<IActionResult> DeleteThread(Guid notebookId, Guid threadId, CancellationToken ct)
    {
        await Sender.Send(new DeleteAiThreadCommand(notebookId, threadId), ct);
        return NoContent();
    }

    [HttpGet("notebooks/{notebookId:guid}/threads/{threadId:guid}/messages")]
    public async Task<ActionResult<IReadOnlyList<AiMessageDto>>> GetMessages(
        Guid notebookId,
        Guid threadId,
        CancellationToken ct)
    {
        return Ok(await Sender.Send(new GetAiThreadMessagesQuery(notebookId, threadId), ct));
    }

    [HttpPost("notebooks/{notebookId:guid}/chat/stream")]
    [EnableRateLimiting("ai-chat")]
    public async Task StreamChat(Guid notebookId, [FromBody] StreamChatRequest request, CancellationToken ct)
    {
        var headersStarted = false;

        await streamService.StreamAsync(
            notebookId,
            request.ThreadId,
            request.Message,
            async evt =>
            {
                if (!headersStarted)
                {
                    headersStarted = true;
                    Response.StatusCode = StatusCodes.Status200OK;
                    Response.ContentType = "text/event-stream; charset=utf-8";
                    Response.Headers.CacheControl = "no-store";
                    Response.Headers["X-Accel-Buffering"] = "no";
                    Response.Headers["X-Content-Type-Options"] = "nosniff";
                }

                var payload = JsonSerializer.Serialize(evt, SseJsonOptions);
                await Response.WriteAsync($"data: {payload}\n\n", ct);
                await Response.Body.FlushAsync(ct);
            },
            ct);
    }
}
