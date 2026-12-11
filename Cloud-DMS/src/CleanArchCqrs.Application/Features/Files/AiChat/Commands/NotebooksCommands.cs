using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Domain.Entities;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.AiChat.Commands;

public sealed record CreateAiNotebookCommand(string Name, IReadOnlyList<AiNotebookSourceInput>? InitialSources = null)
    : IRequest<AiNotebookDto>;

public sealed record RenameAiNotebookCommand(Guid NotebookId, string Name) : IRequest<AiNotebookDto>;

public sealed record DeleteAiNotebookCommand(Guid NotebookId) : IRequest<Unit>;

public sealed class CreateAiNotebookCommandValidator : AbstractValidator<CreateAiNotebookCommand>
{
    public CreateAiNotebookCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
    }
}

public sealed class RenameAiNotebookCommandValidator : AbstractValidator<RenameAiNotebookCommand>
{
    public RenameAiNotebookCommandValidator()
    {
        RuleFor(x => x.NotebookId).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
    }
}

public sealed class CreateAiNotebookCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver,
    IMediator mediator) : IRequestHandler<CreateAiNotebookCommand, AiNotebookDto>
{
    public async Task<AiNotebookDto> Handle(CreateAiNotebookCommand request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var notebook = new AiChatNotebook
        {
            TenantId = access.TenantId,
            UserId = access.Actor.UserId,
            Name = request.Name.Trim()
        };

        db.AiChatNotebooks.Add(notebook);
        await db.SaveChangesAsync(cancellationToken);

        var sourceCount = 0;
        if (request.InitialSources is { Count: > 0 })
        {
            var added = await mediator.Send(
                new AddNotebookSourcesCommand(notebook.Id, request.InitialSources),
                cancellationToken);
            sourceCount = added.Count;
        }

        return new AiNotebookDto(notebook.Id, notebook.Name, notebook.CreatedAt, notebook.UpdatedAt, sourceCount);
    }
}

public sealed class RenameAiNotebookCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<RenameAiNotebookCommand, AiNotebookDto>
{
    public async Task<AiNotebookDto> Handle(RenameAiNotebookCommand request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var notebook = await db.AiChatNotebooks
            .FirstOrDefaultAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken)
            ?? throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        notebook.Name = request.Name.Trim();
        await db.SaveChangesAsync(cancellationToken);

        var sourceCount = await db.AiChatNotebookFiles.CountAsync(s => s.NotebookId == notebook.Id, cancellationToken);

        return new AiNotebookDto(notebook.Id, notebook.Name, notebook.CreatedAt, notebook.UpdatedAt, sourceCount);
    }
}

public sealed class DeleteAiNotebookCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<DeleteAiNotebookCommand, Unit>
{
    public async Task<Unit> Handle(DeleteAiNotebookCommand request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var notebook = await db.AiChatNotebooks
            .FirstOrDefaultAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken)
            ?? throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        db.AiChatNotebooks.Remove(notebook);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
