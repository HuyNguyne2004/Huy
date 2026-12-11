namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReplacePendingTenantAdmin;

/// <summary>
/// DTO kết quả sau khi thay thế Quản trị viên Doanh nghiệp đang chờ kích hoạt.
/// </summary>
public sealed record ReplacePendingTenantAdminResultDto(
    Guid TenantId,
    string TenantCode,
    Guid NewAdminUserId,
    string NewAdminEmail,
    string NewAdminFullName,
    string Status, // "InvitationSent"
    DateTime InvitationExpiresAt,
    string Message
);
