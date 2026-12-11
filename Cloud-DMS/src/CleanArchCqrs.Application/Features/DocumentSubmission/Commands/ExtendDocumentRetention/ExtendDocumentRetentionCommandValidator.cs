using CleanArchCqrs.Application.Features.Files.Retention;
using FluentValidation;
using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;

public class ExtendDocumentRetentionCommandValidator : AbstractValidator<ExtendDocumentRetentionCommand>
{
    public ExtendDocumentRetentionCommandValidator(IConfiguration? configuration = null)
    {
        var maxDays = FileRetentionPolicy.ResolveMaxDays(configuration);
        var maxYears = Math.Max(1, (int)Math.Round(maxDays / 365.0));

        RuleFor(v => v.FileId)
            .NotEmpty()
            .WithMessage("Mã định danh tệp tin không được để trống.");

        RuleFor(v => v.AdditionalDays)
            .GreaterThan(0)
            .WithMessage("Số ngày gia hạn thêm phải lớn hơn 0.")
            .LessThanOrEqualTo(maxDays)
            .WithMessage($"Số ngày gia hạn tối đa là {maxDays} ngày ({maxYears} năm).");
    }
}

