namespace CleanArchCqrs.Application.Features.TenantAdmin.DTOs;

/// <summary>
/// Thông tin hạn mức phòng ban theo từng nguồn lưu trữ.
/// Trả về bởi <c>GetDepartmentQuotaAllocationsQuery</c> và sau thành công của <c>AdjustDepartmentQuotaByProviderCommand</c>.
/// </summary>
public sealed class DepartmentQuotaAllocationsDto
{
    public Guid DepartmentId   { get; set; }
    public string DepartmentName { get; set; } = string.Empty;
    /// <summary>Tổng GrantedBytes của phòng ban (== Department.StorageQuotaBytes).</summary>
    public long TotalGrantedBytes { get; set; }
    public long MinimumTotalQuotaBytes { get; set; }

    public List<DepartmentQuotaAllocationItemDto> Items { get; set; } = new();
}

/// <summary>
/// Phần hạn mức phòng ban trên một StorageProvider cụ thể.
/// </summary>
public sealed class DepartmentQuotaAllocationItemDto
{
    public Guid   StorageProviderId   { get; set; }
    public string StorageProviderName { get; set; } = string.Empty;
    public string ProviderType        { get; set; } = string.Empty;

    /// <summary>Tổng GrantedBytes phòng ban giữ trên provider này.</summary>
    public long GrantedBytes              { get; set; }
    /// <summary>Phần đã chia cho User + DepartmentShared trên provider này.</summary>
    public long AllocatedToChildrenBytes  { get; set; }
    /// <summary>Phần đã sử dụng thực tế trên provider này.</summary>
    public long UsedBytes                 { get; set; }
    /// <summary>Phần có thể bớt sau khi bảo vệ allocation con thực tế, usage và ngân sách thành viên/Kho chung.</summary>
    public long ReducibleBytes            { get; set; }
    /// <summary>Phần tenant còn trống trên provider này (có thể cấp thêm).</summary>
    public long TenantFreeBytes           { get; set; }

    /// <summary>Giá trị đích tối thiểu (Granted − Reducible).</summary>
    public long MinTargetBytes => GrantedBytes - ReducibleBytes;
    /// <summary>Giá trị đích tối đa (Granted + TenantFree).</summary>
    public long MaxTargetBytes => GrantedBytes + TenantFreeBytes;
}
