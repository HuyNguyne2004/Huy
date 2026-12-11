using FluentValidation;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.ReplacePendingDepartmentLead;

public sealed class ReplacePendingDepartmentLeadCommandValidator : AbstractValidator<ReplacePendingDepartmentLeadCommand>
{
    public ReplacePendingDepartmentLeadCommandValidator()
    {
        RuleFor(x => x.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(x => x.DepartmentId)
            .NotEmpty().WithMessage("DepartmentId không được để trống.");

        // Bắt buộc chọn đúng 1 trong 2 kịch bản: Nhân viên nội bộ HOẶC Mời người mới qua Email
        RuleFor(x => x)
            .Must(x => (x.TargetUserId.HasValue && x.TargetUserId.Value != Guid.Empty && string.IsNullOrWhiteSpace(x.NewAdminEmail))
                    || (!x.TargetUserId.HasValue && !string.IsNullOrWhiteSpace(x.NewAdminEmail)))
            .WithMessage("Vui lòng chọn hoặc chỉ định nhân viên nội bộ, hoặc nhập email mời Trưởng phòng mới bên ngoài.");

        When(x => !string.IsNullOrWhiteSpace(x.NewAdminEmail), () =>
        {
            RuleFor(x => x.NewAdminEmail)
                .EmailAddress().WithMessage("Định dạng email của Trưởng phòng mới không hợp lệ.")
                .MaximumLength(256).WithMessage("Email không được vượt quá 256 ký tự.");

            RuleFor(x => x.NewAdminFirstName)
                .NotEmpty().WithMessage("Tên của Trưởng phòng mới không được để trống.")
                .MaximumLength(50).WithMessage("Tên không được vượt quá 50 ký tự.");

            RuleFor(x => x.NewAdminLastName)
                .NotEmpty().WithMessage("Họ của Trưởng phòng mới không được để trống.")
                .MaximumLength(50).WithMessage("Họ không được vượt quá 50 ký tự.");

            RuleFor(x => x.NewAdminPhoneNumber)
                .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
                .When(x => !string.IsNullOrWhiteSpace(x.NewAdminPhoneNumber));
        });

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú không được vượt quá 500 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Note));
    }
}
