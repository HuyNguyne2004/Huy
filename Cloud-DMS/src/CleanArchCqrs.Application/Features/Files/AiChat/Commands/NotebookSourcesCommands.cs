using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Application.Features.Files.AiChat.Queries;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.AiChat.Commands;

public sealed record AddNotebookSourcesCommand(Guid NotebookId, IReadOnlyList<AiNotebookSourceInput> Sources)
    : IRequest<IReadOnlyList<AiNotebookSourceDto>>;

public sealed record RemoveNotebookSourceCommand(Guid NotebookId, Guid SourceId) : IRequest<Unit>;

public sealed class AddNotebookSourcesCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver,
    IFileAccessService fileAccess,
    IFileAclQuery acl,
    IAiChatContextConfig config,
    IMediator mediator) : IRequestHandler<AddNotebookSourcesCommand, IReadOnlyList<AiNotebookSourceDto>>
{
    public async Task<IReadOnlyList<AiNotebookSourceDto>> Handle(
        AddNotebookSourcesCommand request,
        CancellationToken cancellationToken)
    {
        if (request.Sources.Count == 0)
        {
            throw new AiChatException(400, "AI_SOURCES_EMPTY", "At least one file source must be provided.");
        }

        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var notebook = await db.AiChatNotebooks
            .FirstOrDefaultAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken)
            ?? throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        var existingSources = await db.AiChatNotebookFiles
            .Where(s => s.NotebookId == notebook.Id)
            .ToListAsync(cancellationToken);

        var fileIds = request.Sources.Select(s => s.FileId).Distinct().ToArray();
        var grants = await fileAccess.CheckManyCleanOnlyAsync(access, fileIds, cancellationToken);

        var missingIds = fileIds.Where(id => !grants.ContainsKey(id)).ToArray();
        if (missingIds.Length > 0)
        {
            var nonCleanExists = await (await acl.ReadScopeAsync(access, DateTimeOffset.UtcNow, cancellationToken))
                .AnyAsync(f => missingIds.Contains(f.Id) && f.ScanStatus != "Clean", cancellationToken);

            if (nonCleanExists)
            {
                throw new AiChatException(403, "AI_FILE_NOT_CLEAN", "Files that are Pending, Infected, Failed, or TooLargeToScan cannot be attached to AI Notebook.");
            }

            throw new AiChatException(404, "FILE_NOT_FOUND_OR_ACCESS_DENIED", "One or more selected files were not found or you lack read access.");
        }

        // Kiểm kích thước file: quá MaxFileBytes → trả 422 AI_FILE_TOO_LARGE (REQ-AIM-22)
        var tooLargeIds = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.TenantId == access.TenantId && fileIds.Contains(v.FileId)
                && v.DocumentVersion == db.FileEntries.IgnoreQueryFilters()
                    .Where(f => f.TenantId == access.TenantId && f.Id == v.FileId)
                    .Select(f => f.DocumentVersion).FirstOrDefault()
                && v.SizeBytes > config.MaxFileBytes)
            .Select(v => v.FileId)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        if (tooLargeIds.Length > 0)
            throw new AiChatException(422, "AI_FILE_TOO_LARGE",
                $"File vượt quá giới hạn kích thước ({config.MaxFileBytes / 1024 / 1024} MiB) không thể lập chỉ mục AI.");

        var fileArchiveKinds = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == access.TenantId && fileIds.Contains(f.Id))
            .Select(f => new { f.Id, f.ArchiveKind })
            .ToDictionaryAsync(f => f.Id, f => f.ArchiveKind, cancellationToken);

        var memberIds = request.Sources
            .Where(s => s.ArchiveMemberId.HasValue)
            .Select(s => s.ArchiveMemberId!.Value)
            .Distinct()
            .ToArray();

        var members = memberIds.Length == 0
            ? new Dictionary<(Guid PackageFileId, Guid Id), string>()
            : await db.ArchiveMembers.IgnoreQueryFilters().AsNoTracking()
                .Where(m => m.TenantId == access.TenantId && memberIds.Contains(m.Id))
                .Select(m => new { m.PackageFileId, m.Id, m.Path })
                .ToDictionaryAsync(m => (m.PackageFileId, m.Id), m => m.Path, cancellationToken);

        var existingKeys = existingSources
            .Select(s => (s.FileId, s.TargetMemberKey))
            .ToHashSet();

        var toAdd = new List<AiChatNotebookFile>();
        foreach (var input in request.Sources)
        {
            var archiveKind = fileArchiveKinds.GetValueOrDefault(input.FileId);
            if ((string.Equals(archiveKind, "folder", StringComparison.OrdinalIgnoreCase)
                || string.Equals(archiveKind, "batch", StringComparison.OrdinalIgnoreCase))
                && !input.ArchiveMemberId.HasValue)
            {
                throw new AiChatException(400, "AI_ARCHIVE_MEMBER_REQUIRED", "Folder/batch packages require selecting specific child files.");
            }

            string? memberPath = null;
            if (input.ArchiveMemberId.HasValue)
            {
                if (!members.TryGetValue((input.FileId, input.ArchiveMemberId.Value), out memberPath))
                {
                    throw new AiChatException(404, "AI_ARCHIVE_MEMBER_NOT_FOUND", "Selected archive member was not found.");
                }
            }

            var targetMemberKey = input.ArchiveMemberId ?? Guid.Empty;
            if (!existingKeys.Add((input.FileId, targetMemberKey)))
            {
                continue;
            }

            toAdd.Add(new AiChatNotebookFile
            {
                TenantId = access.TenantId,
                NotebookId = notebook.Id,
                FileId = input.FileId,
                ArchiveMemberId = input.ArchiveMemberId,
                TargetMemberKey = targetMemberKey,
                MemberPathSnapshot = memberPath
            });
        }

        if (existingSources.Count + toAdd.Count > config.MaxFilesPerNotebook)
        {
            throw new AiChatException(
                400,
                "AI_NOTEBOOK_SOURCE_LIMIT_EXCEEDED",
                $"A notebook can contain at most {config.MaxFilesPerNotebook} file sources.");
        }

        if (toAdd.Count > 0)
        {
            db.AiChatNotebookFiles.AddRange(toAdd);
            notebook.SetUpdatedAt();
            await db.SaveChangesAsync(cancellationToken);
        }

        return await mediator.Send(new GetAiNotebookSourcesQuery(notebook.Id), cancellationToken);
    }
}

public sealed class RemoveNotebookSourceCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<RemoveNotebookSourceCommand, Unit>
{
    public async Task<Unit> Handle(RemoveNotebookSourceCommand request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        var notebook = await db.AiChatNotebooks
            .FirstOrDefaultAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken)
            ?? throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        var source = await db.AiChatNotebookFiles
            .FirstOrDefaultAsync(s => s.Id == request.SourceId && s.NotebookId == notebook.Id, cancellationToken)
            ?? throw new AiChatException(404, "AI_SOURCE_NOT_FOUND", "Notebook source not found.");

        db.AiChatNotebookFiles.Remove(source);
        notebook.SetUpdatedAt();
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

