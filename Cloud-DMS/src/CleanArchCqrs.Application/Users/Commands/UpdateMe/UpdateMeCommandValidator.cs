using FluentValidation;

namespace CleanArchCqrs.Application.Users.Commands.UpdateMe;

public sealed class UpdateMeCommandValidator : AbstractValidator<UpdateMeCommand>
{
    public UpdateMeCommandValidator()
    {
        RuleFor(x => x.FirstName)
            .NotEmpty().WithMessage("Ho khong duoc de trong.")
            .MaximumLength(100).WithMessage("Ho khong duoc qua 100 ky tu.");

        RuleFor(x => x.LastName)
            .NotEmpty().WithMessage("Ten khong duoc de trong.")
            .MaximumLength(100).WithMessage("Ten khong duoc qua 100 ky tu.");

        RuleFor(x => x.PhoneNumber).MaximumLength(25)
            .Matches(@"^[0-9+().\-\s]*$").When(x => !string.IsNullOrWhiteSpace(x.PhoneNumber));

        RuleFor(x => x.JobTitle)
            .MaximumLength(100)
            .When(x => x.JobTitle is not null);

        RuleFor(x => x.Location)
            .MaximumLength(100)
            .When(x => x.Location is not null);

        RuleFor(x => x.Timezone)
            .MaximumLength(64)
            .Must(tz => tz is null || IsValidTimezone(tz.Trim()))
            .WithMessage("Timezone must be a valid IANA/Windows timezone id or null.");
    }

    private static bool IsValidTimezone(string tz)
    {
        if (string.IsNullOrEmpty(tz)) return false;
        try { TimeZoneInfo.FindSystemTimeZoneById(tz); return true; }
        catch { return false; }
    }
}
