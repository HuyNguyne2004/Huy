using FluentValidation;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AdjustDepartmentQuotaByProvider;

public sealed class AdjustDepartmentQuotaByProviderCommandValidator
    : AbstractValidator<AdjustDepartmentQuotaByProviderCommand>
{
    public AdjustDepartmentQuotaByProviderCommandValidator()
    {
        RuleFor(v => v.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(v => v.DepartmentId)
            .NotEmpty().WithMessage("DepartmentId không được để trống.");

        RuleFor(v => v.Items)
            .NotNull().WithMessage("Danh sách điều chỉnh không được null.")
            .Must(items => items != null && items.Count > 0)
                .WithMessage("Danh sách điều chỉnh phải có ít nhất một phần tử.")
            .Must(items => items == null || items.Count <= 50)
                .WithMessage("Danh sách điều chỉnh không được vượt quá 50 phần tử.")
            .Must(items => items == null || items.GroupBy(i => i.StorageProviderId).All(g => g.Count() == 1))
                .WithMessage("Không được có StorageProviderId trùng lặp trong danh sách.");

        RuleForEach(v => v.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.StorageProviderId)
                .NotEmpty().WithMessage("StorageProviderId không được để trống.");

            item.RuleFor(i => i.TargetBytes)
                .GreaterThanOrEqualTo(0).WithMessage("TargetBytes không được âm.");

            item.RuleFor(i => i.ExpectedGrantedBytes)
                .GreaterThanOrEqualTo(0).WithMessage("ExpectedGrantedBytes không được âm.");
        });
    }
}
