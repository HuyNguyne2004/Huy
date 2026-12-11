using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.DTOs;

public sealed record FolderDto(Guid Id, string Name, Guid? ParentFolderId, DriveKind DriveKind, Guid DriveOwnerId, DateTime CreatedAt)
{
    public bool IsPendingHandover { get; init; }

    /// <summary>
    /// EARS-28: True khi người đang xem là người tiếp nhận bàn giao của thư mục này
    /// (có ResourceGrant Viewer). FE hiển thị nhãn "Bàn giao cho bạn · Chỉ xem".
    /// </summary>
    public bool IsHandoverRecipient { get; init; }

    /// <summary>
    /// EARS-28: Tên người tiếp nhận bàn giao — chỉ được điền cho người xem là cấp quản lý
    /// (DepartmentAdmin cùng phòng / TenantAdmin quản lý tạm). Null nghĩa là không có người
    /// tiếp nhận cụ thể (kịch bản Trưởng phòng lưu giữ) hoặc người xem không phải quản lý.
    /// </summary>
    public string? HandoverRecipientName { get; init; }
}
public sealed record DriveFileDto(Guid Id, string Name, long SizeBytes, Guid? FolderId, DriveKind DriveKind, Guid DriveOwnerId, DateTime CreatedAt, string? ArchiveKind = null, long? OriginalSizeBytes = null)
{
    /// <summary>Tên tác giả (chủ sở hữu) của tệp — hiển thị trong Kho chung.</summary>
    public string? AuthorName { get; init; }
    /// <summary>Trạng thái quét virus của phiên bản hiện tại — FE dùng để hiển thị badge.</summary>
    public string? ScanStatus { get; init; }
    /// <summary>Siêu dữ liệu mô tả tài liệu (chuẩn DSpace tinh gọn: Title, Author, Keywords,...).</summary>
    public FileMetadataDto? Metadata { get; init; }
    /// <summary>Thời điểm hết hạn lưu trữ tệp tin.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
public sealed record BreadcrumbItemDto(Guid Id, string Name);
public sealed record DriveChildrenDto(IReadOnlyList<FolderDto> Folders, IReadOnlyList<DriveFileDto> Files, IReadOnlyList<BreadcrumbItemDto> Breadcrumb)
{
    /// <summary>True khi thư mục hiện tại hoặc một tổ tiên của nó có IsPendingHandover = true.</summary>
    public bool IsReadOnly { get; init; }
}
