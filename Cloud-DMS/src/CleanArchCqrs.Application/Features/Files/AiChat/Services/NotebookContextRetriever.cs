using System.Linq.Expressions;
using System.Text;
using System.Text.RegularExpressions;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.SearchFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.AiChat.Services;

public sealed record NotebookRetrievalResult(
    IReadOnlyList<FileAccessGrant> Grants,
    IReadOnlyList<AiChatContextChunk> Chunks,
    IReadOnlyList<AiCitationDto> Citations,
    IReadOnlyList<AiSkippedSourceDto> SkippedSources);

public sealed partial class NotebookContextRetriever(
    IApplicationDbContext db,
    IFileAccessService fileAccess,
    IFileAclQuery acl,
    IEmbeddingService embeddingService,
    IVectorSearchService vectorSearch,
    IAiChatContextConfig config)
{
    private const int TargetWindowChars = 1400;
    private const int MaxNeighborLookahead = 14;
    private const int MaxWindowChunks = 15;

    private sealed record ReadySource(
        AiChatNotebookFile Source,
        string FileName,
        Guid GenerationId,
        string? MemberPath,
        int ChunkCount,
        string? MetadataBanner);

    private sealed record ScoredAnchor(
        ReadySource Source,
        FileTextChunk Anchor,
        double Score,
        bool IsTocLike);

    private sealed record ContextWindow(
        ReadySource Source,
        int AnchorOrdinal,
        int StartOrdinal,
        int EndOrdinal,
        string Location,
        string Text,
        double Score,
        bool IsMostlyToc);

    [GeneratedRegex(@"[^\d\s]\d{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingPageNumberRegex();

    public async Task<NotebookRetrievalResult> RetrieveAsync(
        FileAccessContext accessContext,
        IReadOnlyList<AiChatNotebookFile> sources,
        string query,
        CancellationToken ct)
    {
        if (sources.Count == 0)
        {
            throw new AiChatException(400, "AI_NOTEBOOK_EMPTY", "Notebook has no attached files.");
        }

        var distinctFileIds = sources.Select(s => s.FileId).Distinct().ToArray();
        var grants = await fileAccess.CheckManyCleanOnlyAsync(accessContext, distinctFileIds, ct);

        var skipped = new List<AiSkippedSourceDto>();
        var missingIds = distinctFileIds.Where(id => !grants.ContainsKey(id)).ToArray();
        var nonCleanIds = new HashSet<Guid>();

        if (missingIds.Length > 0)
        {
            var readableButBlocked = await (await acl.ReadScopeAsync(accessContext, DateTimeOffset.UtcNow, ct))
                .Where(f => missingIds.Contains(f.Id) && f.ScanStatus != "Clean")
                .Select(f => f.Id)
                .ToListAsync(ct);

            foreach (var id in readableButBlocked)
            {
                nonCleanIds.Add(id);
            }

            foreach (var s in sources.Where(s => !grants.ContainsKey(s.FileId)))
            {
                var reason = nonCleanIds.Contains(s.FileId)
                    ? "AI_FILE_NOT_CLEAN"
                    : "FILE_NOT_FOUND_OR_ACCESS_DENIED";
                skipped.Add(new AiSkippedSourceDto(s.FileId, s.ArchiveMemberId, reason));
            }
        }

        if (grants.Count == 0)
        {
            if (nonCleanIds.Count > 0)
            {
                throw new AiChatException(403, "AI_FILE_NOT_CLEAN", "Attached files are blocked by virus scan policy (CleanOnly).");
            }

            throw new AiChatException(404, "FILE_NOT_FOUND_OR_ACCESS_DENIED", "No accessible Clean files found in this notebook.");
        }

        var grantedFileIds = grants.Keys.ToArray();
        var files = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == accessContext.TenantId && grantedFileIds.Contains(f.Id))
            .Select(f => new
            {
                f.Id,
                f.Name,
                f.DocumentVersion,
                f.ActiveSearchGenerationId,
                Title = f.Metadata != null ? f.Metadata.Title : null,
                Author = f.Metadata != null ? f.Metadata.Author : null,
                Keywords = f.Metadata != null ? f.Metadata.Keywords : null,
                Abstract = f.Metadata != null ? f.Metadata.Abstract : null
            })
            .ToDictionaryAsync(f => f.Id, ct);

        var activeGenIds = files.Values
            .Where(f => f.ActiveSearchGenerationId.HasValue)
            .Select(f => f.ActiveSearchGenerationId!.Value)
            .Distinct()
            .ToArray();

        var generations = activeGenIds.Length == 0
            ? new Dictionary<Guid, (Guid Id, Guid FileId, long DocumentVersion)>()
            : await db.FileSearchGenerations.IgnoreQueryFilters().AsNoTracking()
                .Where(g => g.TenantId == accessContext.TenantId
                    && grantedFileIds.Contains(g.FileId)
                    && activeGenIds.Contains(g.Id)
                    && g.ModelVersion == SearchPolicy.Model
                    && (g.Status == FileSearchStatus.Ready || g.Status == FileSearchStatus.Partial))
                .Select(g => new { g.Id, g.FileId, g.DocumentVersion })
                .ToDictionaryAsync(g => g.Id, g => (g.Id, g.FileId, g.DocumentVersion), ct);

        var memberIds = sources.Where(s => s.ArchiveMemberId.HasValue)
            .Select(s => s.ArchiveMemberId!.Value)
            .Distinct()
            .ToArray();

        var memberPaths = memberIds.Length == 0
            ? new Dictionary<(Guid PackageFileId, Guid MemberId), string>()
            : await db.ArchiveMembers.IgnoreQueryFilters().AsNoTracking()
                .Where(m => m.TenantId == accessContext.TenantId && memberIds.Contains(m.Id))
                .Select(m => new { m.PackageFileId, m.Id, m.Path })
                .ToDictionaryAsync(m => (m.PackageFileId, m.Id), m => m.Path, ct);

        var readySources = new List<ReadySource>();
        foreach (var source in sources)
        {
            if (!grants.TryGetValue(source.FileId, out var grant) || !files.TryGetValue(source.FileId, out var file))
            {
                continue;
            }

            if (file.ActiveSearchGenerationId is null
                || !generations.TryGetValue(file.ActiveSearchGenerationId.Value, out var gen)
                || gen.FileId != file.Id
                || gen.DocumentVersion != grant.DocumentVersion)
            {
                skipped.Add(new AiSkippedSourceDto(source.FileId, source.ArchiveMemberId, "AI_FILE_INDEX_NOT_READY"));
                continue;
            }

            string? memberPath = null;
            if (source.ArchiveMemberId.HasValue)
            {
                if (!memberPaths.TryGetValue((source.FileId, source.ArchiveMemberId.Value), out memberPath))
                {
                    skipped.Add(new AiSkippedSourceDto(source.FileId, source.ArchiveMemberId, "AI_ARCHIVE_MEMBER_NOT_FOUND"));
                    continue;
                }
            }

            var chunkQuery = FilterChunksByMember(
                db.FileTextChunks.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => c.TenantId == accessContext.TenantId && c.GenerationId == gen.Id),
                memberPath);

            var chunkCount = await chunkQuery.CountAsync(ct);
            if (chunkCount == 0)
            {
                skipped.Add(new AiSkippedSourceDto(source.FileId, source.ArchiveMemberId, "AI_NO_EXTRACTABLE_TEXT"));
                continue;
            }

            var displayName = memberPath is null ? file.Name : $"{file.Name} ({memberPath})";
            var banner = BuildMetadataBanner(file.Title, file.Author, file.Keywords, file.Abstract);
            readySources.Add(new ReadySource(source, displayName, gen.Id, memberPath, chunkCount, banner));
        }

        if (readySources.Count == 0)
        {
            if (skipped.Any(s => s.ReasonCode == "AI_FILE_INDEX_NOT_READY"))
            {
                throw new AiChatException(409, "AI_FILE_INDEX_NOT_READY", "Attached files are still being indexed. Please try again shortly.");
            }

            throw new AiChatException(422, "AI_NO_EXTRACTABLE_TEXT", "Attached files contain no extractable text for AI querying.");
        }

        var selectedChunks = await SelectChunksAsync(accessContext, readySources, query, ct);
        if (selectedChunks.Count == 0)
        {
            throw new AiChatException(422, "AI_NO_EXTRACTABLE_TEXT", "Attached files contain no extractable text for AI querying.");
        }

        var citations = selectedChunks
            .Select(c => new AiCitationDto(
                c.FileId,
                c.FileName,
                c.Location,
                c.ChunkOrdinal,
                BuildExcerpt(c.Content)))
            .ToArray();

        var activeGrants = readySources
            .Select(r => grants[r.Source.FileId])
            .DistinctBy(g => g.FileId)
            .ToArray();

        return new NotebookRetrievalResult(activeGrants, selectedChunks, citations, skipped);
    }

    private async Task<List<AiChatContextChunk>> SelectChunksAsync(
        FileAccessContext accessContext,
        List<ReadySource> readySources,
        string query,
        CancellationToken ct)
    {
        var maxChunks = Math.Max(1, config.MaxContextChunks);
        var maxChars = Math.Max(2000, config.MaxTotalPromptChars);
        var totalChunks = readySources.Sum(r => r.ChunkCount);

        if (totalChunks <= maxChunks)
        {
            var smallRows = new List<(ReadySource Source, FileTextChunk Chunk)>();
            foreach (var rs in readySources)
            {
                var rows = await FilterChunksByMember(
                        db.FileTextChunks.IgnoreQueryFilters().AsNoTracking()
                            .Where(c => c.TenantId == accessContext.TenantId && c.GenerationId == rs.GenerationId),
                        rs.MemberPath)
                    .OrderBy(c => c.Ordinal)
                    .ToListAsync(ct);

                foreach (var row in rows)
                {
                    smallRows.Add((rs, row));
                }
            }

            return BuildFinalChunks(
                smallRows.Select(x => (x.Source, x.Chunk.Location ?? $"chunk:{x.Chunk.Ordinal}", x.Chunk.Ordinal, x.Chunk.Text)),
                maxChars);
        }

        var scoreMap = new Dictionary<(Guid GenerationId, int Ordinal), double>();
        var readyFileIds = readySources.Select(r => r.Source.FileId).Distinct().ToArray();
        var embedding = await embeddingService.EmbedQueryAsync(query, ct);
        var vecResult = await vectorSearch.SearchAsync(
            accessContext,
            new SearchRequest(query, null, 200, SearchPolicy.Model, readyFileIds),
            embedding.Values,
            200,
            ct);

        foreach (var c in vecResult.Candidates)
        {
            if (c.GenerationId.HasValue && c.ChunkOrdinal.HasValue)
            {
                var key = (c.GenerationId.Value, c.ChunkOrdinal.Value);
                scoreMap[key] = Math.Max(scoreMap.GetValueOrDefault(key), c.Score);
            }
        }

        var terms = ExtractQueryTerms(query);
        var isSummary = IsSummaryQuery(query);
        var allWindows = new List<ContextWindow>();

        foreach (var rs in readySources)
        {
            var baseQuery = FilterChunksByMember(
                db.FileTextChunks.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => c.TenantId == accessContext.TenantId && c.GenerationId == rs.GenerationId),
                rs.MemberPath);

            var hitOrdinals = scoreMap
                .Where(k => k.Key.GenerationId == rs.GenerationId)
                .OrderByDescending(k => k.Value)
                .Select(k => k.Key.Ordinal)
                .Take(32)
                .ToList();

            var summarySamples = isSummary ? BuildSummarySampleOrdinals(rs.ChunkCount) : Array.Empty<int>();
            var seedOrdinals = hitOrdinals
                .Concat(summarySamples)
                .Append(0)
                .Distinct()
                .ToArray();

            var candidates = await baseQuery
                .Where(c => seedOrdinals.Contains(c.Ordinal))
                .OrderBy(c => c.Ordinal)
                .Take(40)
                .ToListAsync(ct);

            if (terms.Count > 0)
            {
                var termMatches = await baseQuery
                    .Where(BuildTermMatchPredicate(terms))
                    .OrderBy(c => c.Ordinal)
                    .Take(16)
                    .ToListAsync(ct);

                foreach (var tm in termMatches)
                {
                    if (candidates.All(x => x.Id != tm.Id))
                    {
                        candidates.Add(tm);
                    }
                }
            }

            if (candidates.Count == 0)
            {
                candidates = await baseQuery
                    .OrderBy(c => c.Ordinal)
                    .Take(16)
                    .ToListAsync(ct);
            }

            var scoredAnchors = candidates.Select(ch =>
            {
                var vecScore = scoreMap.GetValueOrDefault((rs.GenerationId, ch.Ordinal), 0.0);
                var kwScore = terms.Count == 0
                    ? 0.0
                    : terms.Count(t => ch.Text.Contains(t, StringComparison.OrdinalIgnoreCase)) * 0.15;
                var leadBoost = ch.Ordinal == 0 ? 0.05 : 0.0;
                var summaryBoost = isSummary && summarySamples.Contains(ch.Ordinal) ? 0.35 : 0.0;
                var isToc = IsLikelyTocOrNoise(ch.Text);
                var tocPenalty = isToc ? (isSummary ? -0.60 : -0.35) : 0.0;

                return new ScoredAnchor(rs, ch, vecScore + kwScore + leadBoost + summaryBoost + tocPenalty, isToc);
            })
            .OrderByDescending(a => a.Score)
            .ThenBy(a => a.Anchor.Ordinal)
            .Take(16)
            .ToList();

            if (scoredAnchors.Count == 0) continue;

            var rangePredicate = BuildOrdinalRangePredicate(
                scoredAnchors.Select(a => (Math.Max(0, a.Anchor.Ordinal - 1), a.Anchor.Ordinal + MaxNeighborLookahead)));

            var neighborRows = await baseQuery
                .Where(rangePredicate)
                .OrderBy(c => c.Ordinal)
                .ToListAsync(ct);

            var neighborByOrdinal = neighborRows
                .GroupBy(c => c.Ordinal)
                .ToDictionary(g => g.Key, g => g.First());

            var sourceWindows = new List<ContextWindow>();
            foreach (var anchor in scoredAnchors)
            {
                var window = BuildMergedWindow(anchor, neighborByOrdinal);
                if (window is not null)
                {
                    sourceWindows.Add(window);
                }
            }

            allWindows.AddRange(sourceWindows);
        }

        // Deduplicate overlapping windows and ensure fair coverage across all ready sources
        var selectedWindows = new List<ContextWindow>();
        var coveredByGen = new Dictionary<Guid, HashSet<int>>();

        bool OverlapsCovered(ContextWindow w)
        {
            if (!coveredByGen.TryGetValue(w.Source.GenerationId, out var set)) return false;
            return set.Contains(w.AnchorOrdinal);
        }

        void MarkCovered(ContextWindow w)
        {
            if (!coveredByGen.TryGetValue(w.Source.GenerationId, out var set))
            {
                set = new HashSet<int>();
                coveredByGen[w.Source.GenerationId] = set;
            }
            for (var i = w.StartOrdinal; i <= w.EndOrdinal; i++)
            {
                set.Add(i);
            }
        }

        IOrderedEnumerable<ContextWindow> RankWindows(IEnumerable<ContextWindow> items) => items
            .OrderBy(w => w.IsMostlyToc)
            .ThenByDescending(w => w.Score)
            .ThenByDescending(w => w.Text.Length >= 150)
            .ThenBy(w => w.StartOrdinal);

        // Pass 1: guarantee at least 1 best non-overlapping window per ready source
        foreach (var rs in readySources)
        {
            if (selectedWindows.Count >= maxChunks) break;
            var bestForSource = RankWindows(allWindows.Where(w => ReferenceEquals(w.Source, rs)))
                .FirstOrDefault(w => !OverlapsCovered(w));
            if (bestForSource is not null)
            {
                selectedWindows.Add(bestForSource);
                MarkCovered(bestForSource);
            }
        }

        // Pass 2: fill remaining slots globally up to maxChunks
        foreach (var w in RankWindows(allWindows))
        {
            if (selectedWindows.Count >= maxChunks) break;
            if (!OverlapsCovered(w))
            {
                selectedWindows.Add(w);
                MarkCovered(w);
            }
        }

        var ordered = selectedWindows
            .OrderBy(w => w.Source.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.StartOrdinal)
            .Select(w => (w.Source, w.Location, w.AnchorOrdinal, w.Text));

        return BuildFinalChunks(ordered, maxChars);
    }

    private static ContextWindow? BuildMergedWindow(
        ScoredAnchor scored,
        Dictionary<int, FileTextChunk> neighborByOrdinal)
    {
        var anchorOrd = scored.Anchor.Ordinal;
        var startOrd = anchorOrd;

        // If the preceding chunk looks like a short heading/label (and not TOC), include it for context
        if (neighborByOrdinal.TryGetValue(anchorOrd - 1, out var prevChunk))
        {
            var prevTrimmed = prevChunk.Text.Trim();
            if (!string.IsNullOrWhiteSpace(prevTrimmed) && prevTrimmed.Length <= 140 && !IsLikelyTocOrNoise(prevTrimmed))
            {
                startOrd = anchorOrd - 1;
            }
        }

        var sb = new StringBuilder();
        var endOrd = startOrd;
        string? firstLoc = null;
        string? lastLoc = null;
        var count = 0;
        var tocCount = 0;

        for (var ord = startOrd; ord <= anchorOrd + MaxNeighborLookahead && count < MaxWindowChunks; ord++)
        {
            if (!neighborByOrdinal.TryGetValue(ord, out var chunk))
            {
                if (ord > anchorOrd) break;
                continue;
            }

            var piece = chunk.Text.Trim();
            if (string.IsNullOrWhiteSpace(piece)) continue;

            if (sb.Length > 0 && sb.Length + 1 + piece.Length > TargetWindowChars)
            {
                break;
            }

            if (sb.Length > 0) sb.Append('\n');
            sb.Append(piece);

            firstLoc ??= chunk.Location;
            lastLoc = chunk.Location;
            endOrd = ord;
            count++;

            if (IsLikelyTocOrNoise(piece))
            {
                tocCount++;
            }
        }

        if (sb.Length == 0) return null;

        var isMostlyToc = count > 0 && tocCount * 2 >= count && sb.Length < 450;
        var loc = FormatRangeLocation(firstLoc, lastLoc, startOrd, endOrd);

        return new ContextWindow(
            scored.Source,
            anchorOrd,
            startOrd,
            endOrd,
            loc,
            sb.ToString(),
            scored.Score,
            isMostlyToc);
    }

    private List<AiChatContextChunk> BuildFinalChunks(
        IEnumerable<(ReadySource Source, string Location, int Ordinal, string Text)> items,
        int maxChars)
    {
        var result = new List<AiChatContextChunk>();
        var usedChars = 0;
        var bannerAddedForFile = new HashSet<Guid>();

        foreach (var (rs, location, ordinal, rawText) in items)
        {
            var content = rawText.Trim();
            if (bannerAddedForFile.Add(rs.Source.FileId) && !string.IsNullOrWhiteSpace(rs.MetadataBanner))
            {
                content = $"{rs.MetadataBanner}\n\n{content}";
            }

            var remaining = maxChars - usedChars;
            if (remaining <= 0) break;

            if (content.Length > remaining)
            {
                content = content[..remaining];
            }

            usedChars += content.Length;
            result.Add(new AiChatContextChunk(
                rs.Source.FileId,
                rs.FileName,
                location,
                ordinal,
                content));
        }

        return result;
    }

    private static string FormatRangeLocation(string? firstLoc, string? lastLoc, int startOrd, int endOrd)
    {
        if (string.IsNullOrWhiteSpace(firstLoc))
        {
            return startOrd == endOrd ? $"chunk:{startOrd}" : $"chunks:{startOrd}..{endOrd}";
        }

        if (startOrd == endOrd || string.IsNullOrWhiteSpace(lastLoc) || firstLoc == lastLoc)
        {
            return firstLoc;
        }

        return $"{firstLoc} -> {lastLoc}";
    }

    private static bool IsSummaryQuery(string query)
    {
        var q = query.ToLowerInvariant();
        return q.Contains("tÃ³m táº¯t")
            || q.Contains("tá»•ng quan")
            || q.Contains("tá»•ng há»£p")
            || q.Contains("ná»™i dung chÃ­nh")
            || q.Contains("giá»›i thiá»‡u chung")
            || q.Contains("summary")
            || q.Contains("summarize")
            || q.Contains("overview")
            || q.Contains("main points");
    }

    private static int[] BuildSummarySampleOrdinals(int chunkCount)
    {
        if (chunkCount <= 0) return Array.Empty<int>();
        // Skip the very first ~12% (cover + TOC) when large enough, and sample evenly across body sections
        var startRatio = chunkCount >= 25 ? 0.16 : 0.05;
        var ratios = new[] { startRatio, 0.30, 0.45, 0.60, 0.75, 0.88 };
        return ratios
            .Select(r => Math.Clamp((int)Math.Floor(chunkCount * r), 0, Math.Max(0, chunkCount - 1)))
            .Distinct()
            .ToArray();
    }

    private static bool IsLikelyTocOrNoise(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return true;
        if (trimmed.Equals("Table of Contents", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Má»¥c lá»¥c", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Length < 60 && TrailingPageNumberRegex().IsMatch(trimmed))
        {
            return true;
        }

        return false;
    }

    private static IQueryable<FileTextChunk> FilterChunksByMember(IQueryable<FileTextChunk> query, string? memberPath)
    {
        if (string.IsNullOrWhiteSpace(memberPath))
        {
            return query;
        }

        var prefix = memberPath + "#";
        return query.Where(c => c.Location == memberPath || (c.Location != null && c.Location.StartsWith(prefix)));
    }

    private static Expression<Func<FileTextChunk, bool>> BuildOrdinalRangePredicate(IEnumerable<(int Start, int End)> ranges)
    {
        var param = Expression.Parameter(typeof(FileTextChunk), "c");
        var ordProp = Expression.Property(param, nameof(FileTextChunk.Ordinal));

        Expression? body = null;
        foreach (var (start, end) in ranges)
        {
            var gte = Expression.GreaterThanOrEqual(ordProp, Expression.Constant(start));
            var lte = Expression.LessThanOrEqual(ordProp, Expression.Constant(end));
            var between = Expression.AndAlso(gte, lte);
            body = body is null ? between : Expression.OrElse(body, between);
        }

        return Expression.Lambda<Func<FileTextChunk, bool>>(body ?? Expression.Constant(false), param);
    }

    private static Expression<Func<FileTextChunk, bool>> BuildTermMatchPredicate(IReadOnlyList<string> terms)
    {
        var param = Expression.Parameter(typeof(FileTextChunk), "c");
        var textProp = Expression.Property(param, nameof(FileTextChunk.Text));
        var containsMethod = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;

        Expression? body = null;
        foreach (var term in terms)
        {
            var call = Expression.Call(textProp, containsMethod, Expression.Constant(term));
            body = body is null ? call : Expression.OrElse(body, call);
        }

        return Expression.Lambda<Func<FileTextChunk, bool>>(body ?? Expression.Constant(false), param);
    }

    private static readonly char[] QueryTermSeparators =
        [' ', '\t', '\r', '\n', ',', '.', ';', ':', '?', '!', '(', ')', '[', ']'];

    private static IReadOnlyList<string> ExtractQueryTerms(string query) =>
        query.Split(QueryTermSeparators,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToArray();

    private static string? BuildMetadataBanner(string? title, string? author, string? keywords, string? @abstract)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(title)) sb.AppendLine($"[Metadata Title: {title.Trim()}]");
        if (!string.IsNullOrWhiteSpace(author)) sb.AppendLine($"[Metadata Author: {author.Trim()}]");
        if (!string.IsNullOrWhiteSpace(keywords)) sb.AppendLine($"[Metadata Keywords: {keywords.Trim()}]");
        if (!string.IsNullOrWhiteSpace(@abstract))
        {
            var trimmed = @abstract.Trim();
            if (trimmed.Length > 400) trimmed = trimmed[..400];
            sb.AppendLine($"[Metadata Abstract: {trimmed}]");
        }

        return sb.Length == 0 ? null : sb.ToString().TrimEnd();
    }

    private static string BuildExcerpt(string content)
    {
        var singleLine = content.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 220 ? singleLine : singleLine[..217] + "...";
    }
}

