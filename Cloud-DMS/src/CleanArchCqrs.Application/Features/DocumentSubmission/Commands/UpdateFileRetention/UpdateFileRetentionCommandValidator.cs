using CleanArchCqrs.Application.Features.Files.Retention;
using FluentValidation;
using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateFileRetention;

public class UpdateFileRetentionCommandValidator : AbstractValidator<UpdateFileRetentionCommand>
{
    public UpdateFileRetentionCommandValidator(IConfiguration? configuration = null)
    {
        var maxDays = FileRetentionPolicy.ResolveMaxDays(configuration);

        RuleFor(v => v.FileId)
            .NotEmpty()
            .WithMessage("Mã định danh tệp tin không được để trống.");

        RuleFor(v => v)
            .Must(v => v.RetentionDays.HasValue ^ v.NewExpiresAt.HasValue)
            .WithMessage("Vui lòng chỉ cung cấp số ngày lưu trữ mới hoặc ngày hết hạn mới (không gửi đồng thời cả hai).");

        RuleFor(v => v.RetentionDays)
            .InclusiveBetween(1, maxDays)
            .When(v => v.RetentionDays.HasValue)
            .WithMessage(FileRetentionPolicy.GetInvalidRetentionDaysMessage(maxDays));

        RuleFor(v => v.NewExpiresAt)
            .Must(d => d.HasValue && d.Value > DateTimeOffset.UtcNow && d.Value <= DateTimeOffset.UtcNow.AddDays(maxDays + 1))
            .When(v => v.NewExpiresAt.HasValue && !v.RetentionDays.HasValue)
            .WithMessage($"Ngày hết hạn mới phải nằm trong tương lai và không vượt quá {maxDays} ngày.");
    }
}
