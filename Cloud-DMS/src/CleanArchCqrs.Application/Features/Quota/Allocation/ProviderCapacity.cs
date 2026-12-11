using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Tính dung lượng còn lại có thể cấp trên một tài khoản lưu trữ.
/// </summary>
public static class ProviderCapacity
{
    /// <summary>Dung lượng mặc định khi tài khoản chưa cấu hình TotalCapacityBytes: 15 GiB.</summary>
    public const long DefaultCapacityBytes = 15L * 1024 * 1024 * 1024;

    /// <summary>Tỉ lệ phần trăm khoảng chừa mặc định.</summary>
    public const int DefaultHeadroomPercent = 10;

    /// <summary>Trần khoảng chừa tuyệt đối mặc định: 20 GiB.</summary>
    public const long DefaultHeadroomCapBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>
    /// Ngưỡng để coi tài khoản đã có thể tiếp nhận thêm: còn ít nhất 1 GiB trống.
    /// </summary>
    public const long FullRecoveryThresholdBytes = 1L << 30; // 1 GiB

    /// <summary>
    /// Khoảng chừa trên provider: <c>min(cap × percent / 100, capBytes)</c>.<br/>
    /// Chỉ ảnh hưởng đến bước cấp quota, không hiển thị trong RealFreeBytes.
    /// </summary>
    public static long HeadroomBytes(StorageProvider provider)
    {
        long cap = provider.TotalCapacityBytes > 0 ? provider.TotalCapacityBytes : DefaultCapacityBytes;
        int percent = provider.HeadroomPercent ?? DefaultHeadroomPercent;
        long capBytes = provider.HeadroomCapBytes ?? DefaultHeadroomCapBytes;
        return Math.Min(cap * percent / 100, capBytes);
    }

    /// <summary>
    /// Dung lượng còn có thể cấp cho tenant trên <paramref name="provider"/>.<br/>
    /// <c>cap = TotalCapacityBytes &gt; 0 ? TotalCapacityBytes : DefaultCapacityBytes</c><br/>
    /// <c>result = max(0, cap − ExternalUsedBytes − grantedToTenants − HeadroomBytes − migrationReserved)</c>
    /// </summary>
    /// <param name="provider">Tài khoản lưu trữ.</param>
    /// <param name="grantedToTenants">
    /// Tổng <c>GrantedBytes</c> của tất cả <c>QuotaAllocation</c> có <c>OwnerKind == Tenant</c>
    /// trên tài khoản này — do caller tính và truyền vào.
    /// </param>
    public static long AvailableForGrant(StorageProvider provider, long grantedToTenants)
    {
        long cap = provider.TotalCapacityBytes > 0 ? provider.TotalCapacityBytes : DefaultCapacityBytes;
        return Math.Max(0, cap - provider.ExternalUsedBytes - grantedToTenants - HeadroomBytes(provider));
    }

    /// <summary>
    /// Dung lượng thực sự còn trống trên tài khoản (chưa dùng bởi bất kỳ nguồn nào).<br/>
    /// <c>result = max(0, cap − ExternalUsedBytes − UsedCapacityBytes)</c>
    /// </summary>
    public static long RealFreeBytes(StorageProvider provider)
    {
        long cap = provider.TotalCapacityBytes > 0 ? provider.TotalCapacityBytes : DefaultCapacityBytes;
        return Math.Max(0, cap - provider.ExternalUsedBytes - provider.UsedCapacityBytes);
    }

    /// <summary>
    /// Tính dung lượng đã dùng bên ngoài hệ thống từ số liệu báo cáo của nhà cung cấp.<br/>
    /// <c>result = max(0, reportedUsedBytes − systemUsedBytes)</c>
    /// </summary>
    public static long ExternalUsedFrom(long reportedUsedBytes, long systemUsedBytes)
        => Math.Max(0, reportedUsedBytes - systemUsedBytes);
}
