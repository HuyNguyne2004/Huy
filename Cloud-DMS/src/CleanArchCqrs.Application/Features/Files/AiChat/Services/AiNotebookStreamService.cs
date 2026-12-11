using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.AiChat.Services;

public sealed record AiStreamClientEvent(
    string Type,
    Guid? ThreadId = null,
    Guid? MessageId = null,
    string? Text = null,
    IReadOnlyList<AiCitationDto>? Citations = null,
    IReadOnlyList<AiSkippedSourceDto>? SkippedSources = null,
    string? Code = null,
    string? Message = null);

public sealed class AiNotebookStreamService(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver,
    IFileAccessService fileAccess,
    NotebookContextRetriever retriever,
    IAiChatService aiChatService,
    IAiChatContextConfig config)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task StreamAsync(
        Guid notebookId,
        Guid? threadId,
        string message,
        Func<AiStreamClientEvent, Task> emit,
        CancellationToken ct)
    {
        var trimmed = message?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new AiChatException(400, "AI_MESSAGE_EMPTY", "Message cannot be empty.");
        }

        if (trimmed.Length > config.MaxMessageLength)
        {
            throw new AiChatException(400, "AI_MESSAGE_TOO_LONG", $"Message cannot exceed {config.MaxMessageLength} characters.");
        }

        var access = await accessResolver.ResolveContextAsync(ct);

        var notebook = await db.AiChatNotebooks
            .FirstOrDefaultAsync(n => n.Id == notebookId && n.UserId == access.Actor.UserId, ct)
            ?? throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        var sources = await db.AiChatNotebookFiles.AsNoTracking()
            .Where(s => s.NotebookId == notebook.Id)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(ct);

        var retrieval = await retriever.RetrieveAsync(access, sources, trimmed, ct);

        AiChatThread thread;
        if (threadId.HasValue)
        {
            thread = await db.AiChatThreads
                .FirstOrDefaultAsync(t => t.Id == threadId.Value && t.NotebookId == notebook.Id && t.UserId == access.Actor.UserId, ct)
                ?? throw new AiChatException(404, "AI_THREAD_NOT_FOUND", "Chat thread not found.");
        }
        else
        {
            var autoTitle = trimmed.Length <= 60 ? trimmed : trimmed[..57] + "...";
            thread = new AiChatThread
            {
                TenantId = access.TenantId,
                NotebookId = notebook.Id,
                UserId = access.Actor.UserId,
                Title = autoTitle
            };
            db.AiChatThreads.Add(thread);
            await db.SaveChangesAsync(ct);
        }

        var historyLimit = Math.Max(0, config.MaxHistoryTurns * 2);
        var history = historyLimit == 0
            ? Array.Empty<AiChatHistoryTurn>()
            : (await db.AiChatMessages.AsNoTracking()
                .Where(m => m.ThreadId == thread.Id && !m.IsAborted)
                .OrderByDescending(m => m.CreatedAt)
                .Take(historyLimit)
                .ToListAsync(ct))
                .OrderBy(m => m.CreatedAt)
                .Select(m => new AiChatHistoryTurn(m.Role, m.Content))
                .ToArray();

        // TOCTOU guard right before calling external/sidecar LLM
        await fileAccess.AssertStillValidAsync(access, retrieval.Grants, ct);

        var userMessage = new AiChatMessage
        {
            TenantId = access.TenantId,
            ThreadId = thread.Id,
            Role = "user",
            Content = trimmed
        };
        db.AiChatMessages.Add(userMessage);

        db.AuditLogs.Add(new AuditLog
        {
            TenantId = access.TenantId,
            UserId = access.Actor.UserId,
            Action = "AiNotebookQueried",
            EntityName = "AiChatNotebook",
            EntityId = notebook.Id,
            Details = JsonSerializer.Serialize(new
            {
                threadId = thread.Id,
                sourceCount = sources.Count,
                grantedFileCount = retrieval.Grants.Count,
                chunkCount = retrieval.Chunks.Count,
                skippedCount = retrieval.SkippedSources.Count
            }, JsonOptions)
        });

        thread.SetUpdatedAt();
        notebook.SetUpdatedAt();
        await db.SaveChangesAsync(ct);

        await emit(new AiStreamClientEvent(
            "meta",
            ThreadId: thread.Id,
            Citations: retrieval.Citations,
            SkippedSources: retrieval.SkippedSources));

        var sidecarRequest = new AiChatSidecarRequest(
            config.Model,
            trimmed,
            history,
            retrieval.Chunks);

        var buffer = new StringBuilder();
        var citationsJson = JsonSerializer.Serialize(retrieval.Citations, JsonOptions);
        var completed = false;
        var failed = false;

        try
        {
            await foreach (var evt in aiChatService.StreamChatAsync(sidecarRequest, ct))
            {
                if (evt.Type is "token" or "chunk" && !string.IsNullOrEmpty(evt.Text))
                {
                    buffer.Append(evt.Text);
                    await emit(new AiStreamClientEvent("token", ThreadId: thread.Id, Text: evt.Text));
                }
                else if (evt.Type == "error")
                {
                    failed = true;
                    await emit(new AiStreamClientEvent(
                        "error",
                        ThreadId: thread.Id,
                        Code: evt.Code ?? "AI_STREAM_ERROR",
                        Message: evt.Message ?? "AI generation failed."));
                    break;
                }
                else if (evt.Type == "done")
                {
                    completed = true;
                    var finalContent = !string.IsNullOrWhiteSpace(evt.FullResponse)
                        ? evt.FullResponse
                        : buffer.ToString();

                    var assistantMessage = new AiChatMessage
                    {
                        TenantId = access.TenantId,
                        ThreadId = thread.Id,
                        Role = "assistant",
                        Content = finalContent,
                        CitationsJson = citationsJson,
                        IsAborted = false
                    };
                    db.AiChatMessages.Add(assistantMessage);
                    thread.SetUpdatedAt();
                    await db.SaveChangesAsync(CancellationToken.None);

                    await emit(new AiStreamClientEvent(
                        "done",
                        ThreadId: thread.Id,
                        MessageId: assistantMessage.Id));
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client aborted SSE connection; persist partial response if any
            if (buffer.Length > 0)
            {
                db.AiChatMessages.Add(new AiChatMessage
                {
                    TenantId = access.TenantId,
                    ThreadId = thread.Id,
                    Role = "assistant",
                    Content = buffer.ToString(),
                    CitationsJson = citationsJson,
                    IsAborted = true
                });
                await db.SaveChangesAsync(CancellationToken.None);
            }
            return;
        }

        if (!completed && !failed && buffer.Length > 0)
        {
            var assistantMessage = new AiChatMessage
            {
                TenantId = access.TenantId,
                ThreadId = thread.Id,
                Role = "assistant",
                Content = buffer.ToString(),
                CitationsJson = citationsJson,
                IsAborted = true
            };
            db.AiChatMessages.Add(assistantMessage);
            await db.SaveChangesAsync(CancellationToken.None);
            await emit(new AiStreamClientEvent("done", ThreadId: thread.Id, MessageId: assistantMessage.Id));
        }
    }
}
