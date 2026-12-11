using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Queries.CheckFileConflicts;

public sealed record CheckFileConflictsQuery(
    DriveKind Drive,
    Guid? DepartmentId,
    Guid? FolderId,
    IReadOnlyList<string> FileNames) : IRequest<Result<CheckFileConflictsResultDto>>;

public sealed record FileConflictItemDto(
    string OriginalFileName,
    Guid ExistingFileId,
    string ExistingFileName,
    long SizeBytes,
    DateTime UpdatedAt,
    long DocumentVersion,
    string SuggestedKeepBothName);

public sealed record CheckFileConflictsResultDto(
    IReadOnlyList<FileConflictItemDto> Conflicts);
