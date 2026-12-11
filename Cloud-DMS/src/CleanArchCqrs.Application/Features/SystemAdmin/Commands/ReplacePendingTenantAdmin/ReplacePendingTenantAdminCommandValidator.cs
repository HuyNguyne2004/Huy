using FluentValidation;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReplacePendingTenantAdmin;

public sealed class ReplacePendingTenantAdminCommandValidator : AbstractValidator<ReplacePendingTenantAdminCommand>
{
    public ReplacePendingTenantAdminCommandValidator()
    {
        RuleFor(x => x.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email kích hoạt không được để trống.")
            .EmailAddress().WithMessage("Định dạng email kích hoạt không hợp lệ.")
            .MaximumLength(256).WithMessage("Email không được vượt quá 256 ký tự.");

        RuleFor(x => x.FirstName)
            .NotEmpty().WithMessage("Tên không được để trống.")
            .MaximumLength(50).WithMessage("Tên không được vượt quá 50 ký tự.");

        RuleFor(x => x.LastName)
            .NotEmpty().WithMessage("Họ không được để trống.")
            .MaximumLength(50).WithMessage("Họ không được vượt quá 50 ký tự.");

        RuleFor(x => x.PhoneNumber)
            .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.PhoneNumber));

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú không được vượt quá 500 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Note));
    }
}
