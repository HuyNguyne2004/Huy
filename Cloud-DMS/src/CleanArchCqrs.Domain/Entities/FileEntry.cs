using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class FileEntry : BaseEntity
{
    public bool IsStoragePending { get; set; }
    // Null identifies legacy objects; file/folder/batch identifies transparent ZIP storage.
    public string? ArchiveKind { get; set; }
    public long? OriginalSizeBytes { get; set; }
    public long DocumentVersion { get; set; } = 1;
    public Guid? ActiveSearchGenerationId { get; set; }

    public Guid TenantId { get; set; }
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }

    public Guid OwnerId { get; set; }

    public Guid? OwningDepartmentId { get; set; }

    public Guid? FolderId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string StorageKey { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public string? Hash { get; set; }

    public string ScanStatus { get; set; } = "Clean";

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public User? DeletedByUser { get; set; }

    public FileLifecycle Lifecycle { get; set; } = FileLifecycle.Active;

    public long AuthorizationVersion { get; set; } = 1;

    public DateTimeOffset? QuotaReleasedAt { get; set; }

    /// <summary>Thời điểm tệp tin tự động hết hạn lưu trữ (do Người tải lên quyết định).</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>
    /// Thời điểm gửi cảnh báo hết hạn gần nhất cho tệp. Kết hợp với <see cref="ExpiryReminderStage"/>
    /// để biết đã nhắc ở mốc nào và cách đây bao lâu (dùng cho điều kiện đưa vào thùng rác).
    /// </summary>
    public DateTimeOffset? ExpiryWarningSentAt { get; set; }

    /// <summary>
    /// Mốc cảnh báo hết hạn (số ngày) gần nhất đã được gửi cho tệp: 7, 3 hoặc 1.
    /// null = chưa gửi cảnh báo nào. Giá trị càng nhỏ nghĩa là đã nhắc ở mốc càng gấp.
    /// Reset về null khi chủ sở hữu gia hạn để kích hoạt lại chu kỳ cảnh báo.
    /// </summary>
    public int? ExpiryReminderStage { get; set; }

    public Guid? StorageProviderId { get; set; }
    public StorageProvider? StorageProvider { get; set; }

    // --- Drive fields ---
    /// <summary>Loại drive mà tệp thuộc về.</summary>
    public DriveKind DriveKind { get; set; }

    /// <summary>ID chủ sở hữu drive (người dùng hoặc phòng ban).</summary>
    public Guid DriveOwnerId { get; set; }

    /// <summary>ID phân bổ hạn mức tương ứng với tệp này.</summary>
    public Guid? QuotaAllocationId { get; set; }

    /// <summary>
    /// Nếu tệp bị xóa cùng với một thư mục, lưu ID thư mục đó.
    /// </summary>
    public Guid? TrashedWithFolderId { get; set; }

    /// <summary>Tên file trên nhà cung cấp bị lệch so với tên logic (cần đồng bộ).</summary>
    public bool ProviderNameOutOfSync { get; set; }

    public Tenant Tenant { get; set; } = null!;

    public User Owner { get; set; } = null!;

    public Department? OwningDepartment { get; set; }

    public Folder? Folder { get; set; }

    public ICollection<FileShare> Shares { get; set; } = new List<FileShare>();

    /// <summary>
    /// Siêu dữ liệu mô tả nội dung tài liệu theo chuẩn DSpace tinh gọn (liên kết 1-1).
    /// </summary>
    public virtual FileMetadata? Metadata { get; set; }
}
