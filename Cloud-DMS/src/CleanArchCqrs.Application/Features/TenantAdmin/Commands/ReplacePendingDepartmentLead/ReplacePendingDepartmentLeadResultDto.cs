namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.ReplacePendingDepartmentLead;

/// <summary>
/// DTO kết quả sau khi thay thế Trưởng phòng ban đang chờ kích hoạt.
/// </summary>
public sealed record ReplacePendingDepartmentLeadResultDto(
    Guid DepartmentId,
    Guid OldPendingLeadId,
    Guid NewLeadId,
    string NewLeadEmail,
    string NewLeadFullName,
    string SuccessionType, // "InternalEmployee" hoặc "ExternalInvitation"
    int TransferredFoldersCount,
    int TransferredFilesCount,
    long TransferredQuotaBytes,
    DateTime? InvitationExpiresAt,
    string Message
);
