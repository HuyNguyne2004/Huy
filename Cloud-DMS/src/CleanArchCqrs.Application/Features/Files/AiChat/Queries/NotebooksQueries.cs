using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.SearchFiles;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.AiChat.Queries;

public sealed record GetAiNotebooksQuery() : IRequest<IReadOnlyList<AiNotebookDto>>;

public sealed record GetAiNotebookSourcesQuery(Guid NotebookId) : IRequest<IReadOnlyList<AiNotebookSourceDto>>;

public sealed class GetAiNotebooksQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver) : IRequestHandler<GetAiNotebooksQuery, IReadOnlyList<AiNotebookDto>>
{
    public async Task<IReadOnlyList<AiNotebookDto>> Handle(GetAiNotebooksQuery request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);
        return await db.AiChatNotebooks.AsNoTracking()
            .Where(n => n.UserId == access.Actor.UserId)
            .OrderByDescending(n => n.UpdatedAt ?? n.CreatedAt)
            .Select(n => new AiNotebookDto(
                n.Id,
                n.Name,
                n.CreatedAt,
                n.UpdatedAt,
                n.Sources.Count))
            .ToListAsync(cancellationToken);
    }
}

public sealed class GetAiNotebookSourcesQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver accessResolver,
    IFileAccessService fileAccess,
    IAiChatContextConfig aiConfig,
    IAiIndexRequestWriter indexWriter) : IRequestHandler<GetAiNotebookSourcesQuery, IReadOnlyList<AiNotebookSourceDto>>
{
    // Phiên bản model embedding hiện tại — đồng bộ với EmbeddingOptions.PinnedModel (Infrastructure)
    private const string PinnedSearchModel = "intfloat/multilingual-e5-small@614241f622f53c4eeff9890bdc4f31cfecc418b3";

    public async Task<IReadOnlyList<AiNotebookSourceDto>> Handle(GetAiNotebookSourcesQuery request, CancellationToken cancellationToken)
    {
        var access = await accessResolver.ResolveContextAsync(cancellationToken);

        // Q1: kiểm Notebook thuộc người dùng
        var exists = await db.AiChatNotebooks.AsNoTracking()
            .AnyAsync(n => n.Id == request.NotebookId && n.UserId == access.Actor.UserId, cancellationToken);
        if (!exists)
            throw new AiChatException(404, "AI_NOTEBOOK_NOT_FOUND", "Notebook not found.");

        // Q2: lấy danh sách nguồn
        var sources = await db.AiChatNotebookFiles.AsNoTracking()
            .Where(s => s.NotebookId == request.NotebookId)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(cancellationToken);

        if (sources.Count == 0)
            return Array.Empty<AiNotebookSourceDto>();

        var fileIds = sources.Select(s => s.FileId).Distinct().ToArray();

        // Q3: kiểm quyền truy cập từng file
        var grants = await fileAccess.CheckManyCleanOnlyAsync(access, fileIds, cancellationToken);

        // Q4: lấy metadata file + SizeBytes của version hiện hành (correlated subquery)
        var files = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == access.TenantId && fileIds.Contains(f.Id))
            .Select(f => new
            {
                f.Id,
                f.Name,
                f.ArchiveKind,
                f.ScanStatus,
                f.DocumentVersion,
                f.ActiveSearchGenerationId,
                // SizeBytes của FileContentVersion hiện hành để kiểm giới hạn AI
                SizeBytes = (long?)db.FileContentVersions
                    .Where(v => v.FileId == f.Id && v.DocumentVersion == f.DocumentVersion)
                    .Select(v => v.SizeBytes)
                    .FirstOrDefault()
            })
            .ToDictionaryAsync(f => f.Id, cancellationToken);

        // Q5: lấy generation theo fileId (tất cả trạng thái trừ Superseded)
        var allGens = await db.FileSearchGenerations.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.TenantId == access.TenantId
                && fileIds.Contains(g.FileId)
                && g.Status != FileSearchStatus.Superseded)
            .OrderByDescending(g => g.CreatedAt)
            .Select(g => new { g.Id, g.FileId, g.Status, g.FailureCode, g.ModelVersion })
            .ToListAsync(cancellationToken);

        // Nhóm generation theo fileId để tra nhanh
        var readyOrPartialGenIdsByFile = allGens
            .Where(g => (g.Status == FileSearchStatus.Ready || g.Status == FileSearchStatus.Partial)
                && g.ModelVersion == PinnedSearchModel)
            .GroupBy(g => g.FileId)
            .ToDictionary(grp => grp.Key, grp => grp.First().Id);

        var processingGenByFile = allGens
            .Where(g => g.Status == FileSearchStatus.Processing)
            .GroupBy(g => g.FileId)
            .ToDictionary(grp => grp.Key, grp => grp.First());

        var latestFailedByFile = allGens
            .Where(g => g.Status == FileSearchStatus.Failed)
            .GroupBy(g => g.FileId)
            .ToDictionary(grp => grp.Key, grp => grp.First());

        // Q6: outbox AI đang Pending hoặc Processing
        var aiOutbox = await db.DocumentOutboxMessages.AsNoTracking()
            .Where(m => m.TenantId == access.TenantId
                && m.EventType == "DocumentAiIndexRequested"
                && fileIds.Contains(m.FileId)
                && (m.Status == DocumentOutboxStatus.Pending || m.Status == DocumentOutboxStatus.Processing))
            .Select(m => new { m.FileId, m.Status })
            .ToListAsync(cancellationToken);

        var pendingOutboxFiles = aiOutbox
            .Where(m => m.Status == DocumentOutboxStatus.Pending)
            .Select(m => m.FileId).ToHashSet();
        var processingOutboxFiles = aiOutbox
            .Where(m => m.Status == DocumentOutboxStatus.Processing)
            .Select(m => m.FileId).ToHashSet();

        // Tính IndexStatus theo thứ tự ưu tiên PLAN §2.6
        var toEnqueueFileIds = new List<Guid>();
        var result = sources.Select(s =>
        {
            files.TryGetValue(s.FileId, out var file);
            var granted = grants.ContainsKey(s.FileId);

            // ── tương thích ngược: IsIndexReady / IndexStatusCode ──
            var indexReady = granted
                && file?.ActiveSearchGenerationId is Guid activeId
                && readyOrPartialGenIdsByFile.TryGetValue(s.FileId, out var readyId)
                && activeId == readyId;
            var indexCode = !granted ? "AI_FILE_NOT_CLEAN" : (indexReady ? "READY" : "AI_FILE_INDEX_NOT_READY");

            var fileName = granted && file is not null ? file.Name : "(Không có quyền truy cập)";
            var displayName = s.MemberPathSnapshot is null ? fileName : $"{fileName} ({s.MemberPathSnapshot})";

            // ── tính IndexStatus ──
            string indexStatus;
            if (!granted)
            {
                indexStatus = "NotClean";
            }
            else if (file is not null && file.SizeBytes.HasValue && file.SizeBytes.Value > aiConfig.MaxFileBytes)
            {
                indexStatus = "TooLarge";
            }
            else if (file?.ActiveSearchGenerationId is Guid aid
                && readyOrPartialGenIdsByFile.TryGetValue(s.FileId, out var rId) && aid == rId)
            {
                // phân biệt Ready / Partial từ trạng thái gen
                var activeGen = allGens.FirstOrDefault(g => g.Id == aid);
                indexStatus = activeGen?.Status == FileSearchStatus.Partial ? "Partial" : "Ready";
            }
            else if (latestFailedByFile.TryGetValue(s.FileId, out var failedGen)
                && failedGen.FailureCode == "NO_EXTRACTABLE_TEXT")
            {
                indexStatus = "NoText";
            }
            else if (processingOutboxFiles.Contains(s.FileId) || processingGenByFile.ContainsKey(s.FileId))
            {
                indexStatus = "Indexing";
            }
            else if (pendingOutboxFiles.Contains(s.FileId))
            {
                indexStatus = "Queued";
            }
            else if (latestFailedByFile.ContainsKey(s.FileId))
            {
                indexStatus = "Failed";
            }
            else
            {
                // chưa có yêu cầu → xếp hàng (best-effort sau vòng lặp)
                indexStatus = "Queued";
                toEnqueueFileIds.Add(s.FileId);
            }

            return new AiNotebookSourceDto(
                s.Id,
                s.FileId,
                s.ArchiveMemberId,
                displayName,
                fileName,
                s.MemberPathSnapshot,
                granted && file is not null ? file.ArchiveKind : null,
                granted && file is not null ? file.ScanStatus : "Restricted",
                indexReady,
                indexCode,
                s.CreatedAt,
                indexStatus);
        }).ToArray();

        // Best-effort: xếp hàng các file chưa có outbox AI (nhánh 8 theo PLAN §2.6)
        if (toEnqueueFileIds.Count > 0)
        {
            try
            {
                await indexWriter.EnqueueIfNeededAsync(access.TenantId, toEnqueueFileIds, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                indexWriter.Signal();
            }
            catch { /* log tại AiIndexRequestWriter; không làm gián đoạn query */ }
        }

        return result;
    }
}
