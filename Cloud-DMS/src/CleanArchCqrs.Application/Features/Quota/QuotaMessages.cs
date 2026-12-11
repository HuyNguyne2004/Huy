using CleanArchCqrs.Domain.Enums;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.Quota;

/// <summary>
/// Chuỗi thông báo dùng chung cho các lỗi vượt hạn mức.
/// </summary>
public static class QuotaMessages
{
    public const string Locked       = "Đã vượt hạn mức lưu trữ, không thể tải lên.";
    public const string NoPart       = "Không còn phần dung lượng nào đủ chỗ cho tệp này.";
    public const string ProviderFull = "Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo.";
    public const string ReplaceNoRoom       = "Không đủ dung lượng để lưu phiên bản mới của tệp này. Bạn có thể lưu thành tệp mới.";
    public const string ReplaceNoAllocation = "Tệp này chưa được gắn phần dung lượng, vui lòng lưu thành tệp mới.";

    public static string ReduceBelowFloor(QuotaOwnerKind kind, long floorBytes)
    {
        var msg = $"Không thể giảm hạn mức xuống mức này vì dung lượng đang dùng hoặc đã chia xuống cấp dưới là {FormatBytes(floorBytes)}. Mức thấp nhất có thể đặt là {FormatBytes(floorBytes)}.";
        return kind switch
        {
            QuotaOwnerKind.Department => msg + " Hãy giảm hạn mức của nhân viên hoặc Kho chung trước.",
            QuotaOwnerKind.Tenant     => msg + " Hãy giảm hạn mức của các phòng ban trước.",
            _                         => msg,
        };
    }
}
