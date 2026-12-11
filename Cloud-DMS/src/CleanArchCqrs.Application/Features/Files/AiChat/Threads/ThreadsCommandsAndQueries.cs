using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.AiChat.Threads;

public sealed record CreateAiThreadCommand(Guid NotebookId, string? Title = null) : IRequest<AiThreadDto>;

public sealed record DeleteAiThreadCommand(Guid NotebookId, Guid ThreadId) : IRequest<Unit>;

public sealed record GetAiThreadsQuery(Guid NotebookId) : IRequest<IReadOnlyList<AiThreadDto>>;

public sealed record GetAiThreadMessagesQuery(Guid NotebookId, Guid ThreadId) : IRequest<IReadOnlyList<AiMessageDto>>;

public sealed class CreateAiThreadCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<CreateAiThreadCommand, AiThreadDto>
{
    public async Task<AiThreadDto> Handle(CreateAiThreadCommand request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var notebook = await db.AiChatNotebooks
            .FirstOrDefaultAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken)
            ?? throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        var title = string.IsNullOrWhiteSpace(request.Title)
            ? "Đoạn chat mới"
            : request.Title.Trim()[..Math.Min(request.Title.Trim().Length, 200)];

        var thread = new AiChatThread
        {
            TenantId = access.TenantId,
            NotebookId = notebook.Id,
            UserId = access.Actor.UserId,
            Title = title
        };

        db.AiChatThreads.Add(thread);
        notebook.SetUpdatedAt();
        await db.SaveChangesAsync(cancellationToken);

        return new AiThreadDto(thread.Id, thread.NotebookId, thread.Title, thread.CreatedAt, thread.UpdatedAt);
    }
}

public sealed class DeleteAiThreadCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<DeleteAiThreadCommand, Unit>
{
    public async Task<Unit> Handle(DeleteAiThreadCommand request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var thread = await db.AiChatThreads
            .FirstOrDefaultAsync(t => t.Id == request.ThreadId && t.NotebookId == request.NotebookId && t.UserId == access.Actor.UserId, cancellationToken)
            ?? throw new AiChatException(404, "AI_THREAD_NOT_FOUND", "Chat thread not found.");

        db.AiChatThreads.Remove(thread);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

public sealed class GetAiThreadsQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<GetAiThreadsQuery, IReadOnlyList<AiThreadDto>>
{
    public async Task<IReadOnlyList<AiThreadDto>> Handle(GetAiThreadsQuery request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var exists = await db.AiChatNotebooks.AsNoTracking()
            .AnyAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken);
        if (!exists)
        {
            throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");
        }

        return await db.AiChatThreads.AsNoTracking()
            .Where(t => t.NotebookId == request.NotebookId && t.UserId == access.Actor.UserId)
            .OrderByDescending(t => t.UpdatedAt ?? t.CreatedAt)
            .Select(t => new AiThreadDto(t.Id, t.NotebookId, t.Title, t.CreatedAt, t.UpdatedAt))
            .ToListAsync(cancellationToken);
    }
}

public sealed class GetAiThreadMessagesQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<GetAiThreadMessagesQuery, IReadOnlyList<AiMessageDto>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<AiMessageDto>> Handle(GetAiThreadMessagesQuery request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var threadExists = await db.AiChatThreads.AsNoTracking()
            .AnyAsync(t => t.Id == request.ThreadId && t.NotebookId == request.NotebookId && t.UserId == access.Actor.UserId, cancellationToken);
        if (!threadExists)
        {
            throw new AiChatException(404, "AI_THREAD_NOT_FOUND", "Chat thread not found.");
        }

        var rows = await db.AiChatMessages.AsNoTracking()
            .Where(m => m.ThreadId == request.ThreadId)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync(cancellationToken);

        return rows.Select(m => new AiMessageDto(
            m.Id,
            m.ThreadId,
            m.Role,
            m.Content,
            DeserializeCitations(m.CitationsJson),
            m.IsAborted,
            m.CreatedAt)).ToArray();
    }

    private static IReadOnlyList<AiCitationDto> DeserializeCitations(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<AiCitationDto>();
        }

        try
        {
            return JsonSerializer.Deserialize<AiCitationDto[]>(json, JsonOptions) ?? Array.Empty<AiCitationDto>();
        }
        catch (JsonException)
        {
            return Array.Empty<AiCitationDto>();
        }
    }
}
