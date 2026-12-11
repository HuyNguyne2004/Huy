namespace CleanArchCqrs.Application.Features.Files.Queries.GetFileVersions;

public record FileVersionDto(
    Guid Id,
    Guid FileId,
    long DocumentVersion,
    string Hash,
    Guid? ProviderId,
    string ContentType,
    long SizeBytes,
    DateTimeOffset? PhysicalStorageDeletedAt,
    DateTime CreatedAt,
    bool CanRollback,
    bool IsOwner,
    bool IsCurrentVersion
);
