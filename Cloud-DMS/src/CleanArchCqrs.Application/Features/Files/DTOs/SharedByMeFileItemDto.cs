namespace CleanArchCqrs.Application.Features.Files.DTOs;

public record SharedByMeRecipientDto(
    Guid RecipientId,
    string Name,
    string Email,
    string Role,
    DateTime? ExpiresAt,
    DateTime SharedAt,
    string PrincipalKind = "User"
);

public record SharedByMeFileItemDto(
    Guid Id,
    Guid TenantId,
    string Name,
    string ContentType,
    long SizeBytes,
    string ScanStatus,
    Guid? StorageProviderId,
    string? StorageProviderName,
    Guid? DepartmentId,
    string? DepartmentName,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    string? ArchiveKind,
    long? OriginalSizeBytes,
    string? Title,
    string? Author,
    int TotalRecipients,
    DateTime LatestSharedAt,
    List<SharedByMeRecipientDto> Recipients,
    string ResourceType = "file"
);

public record SharedByMeFileListDto(
    List<SharedByMeFileItemDto> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    bool HasMore = false
);
