using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CleanArchCqrs.Infrastructure.Persistence.Converters;

/// <summary>
/// Đảm bảo tất cả DateTime đọc từ MySQL (vốn lưu trữ kiểu datetime không có múi giờ)
/// được gán chính xác DateTimeKind.Utc để System.Text.Json serialize kèm hậu tố 'Z'.
/// </summary>
public class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeConverter()
        : base(
            d => d.Kind == DateTimeKind.Utc ? d : DateTime.SpecifyKind(d, DateTimeKind.Utc),
            d => DateTime.SpecifyKind(d, DateTimeKind.Utc))
    {
    }
}

public class NullableUtcDateTimeConverter : ValueConverter<DateTime?, DateTime?>
{
    public NullableUtcDateTimeConverter()
        : base(
            d => !d.HasValue ? d : (d.Value.Kind == DateTimeKind.Utc ? d : DateTime.SpecifyKind(d.Value, DateTimeKind.Utc)),
            d => !d.HasValue ? d : DateTime.SpecifyKind(d.Value, DateTimeKind.Utc))
    {
    }
}
