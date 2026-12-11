namespace CleanArchCqrs.Application.Features.Files.AiChat.DTOs;

public sealed record AiNotebookDto(
    Guid Id,
    string Name,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    int SourceCount);

public sealed record AiNotebookSourceInput(
    Guid FileId,
    Guid? ArchiveMemberId = null);

public sealed record AiNotebookSourceDto(
    Guid Id,
    Guid FileId,
    Guid? ArchiveMemberId,
    string DisplayName,
    string FileName,
    string? MemberPath,
    string? ArchiveKind,
    string ScanStatus,
    bool IsIndexReady,
    string? IndexStatusCode,
    DateTime AddedAt,
    // trạng thái lập chỉ mục AI: NotClean|TooLarge|Ready|Partial|NoText|Indexing|Queued|Failed
    string IndexStatus);

public sealed record AiThreadDto(
    Guid Id,
    Guid NotebookId,
    string Title,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record AiCitationDto(
    Guid FileId,
    string FileName,
    string Location,
    int ChunkOrdinal,
    string Excerpt);

public sealed record AiMessageDto(
    Guid Id,
    Guid ThreadId,
    string Role,
    string Content,
    IReadOnlyList<AiCitationDto> Citations,
    bool IsAborted,
    DateTime CreatedAt);

public sealed record AiSkippedSourceDto(
    Guid FileId,
    Guid? ArchiveMemberId,
    string ReasonCode);

public sealed record AiChatContextChunk(
    Guid FileId,
    string FileName,
    string Location,
    int ChunkOrdinal,
    string Content);

public sealed record AiChatHistoryTurn(
    string Role,
    string Content);

public sealed record AiChatSidecarRequest(
    string Model,
    string Query,
    IReadOnlyList<AiChatHistoryTurn> History,
    IReadOnlyList<AiChatContextChunk> Chunks);

public sealed record AiChatSidecarEvent(
    string Type,
    string? Text = null,
    string? FullResponse = null,
    string? Code = null,
    string? Message = null);
