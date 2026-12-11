using MediatR;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed record AdminDisableTwoFactorCommand(Guid UserId) : IRequest<AdminDisableTwoFactorResult>;

public sealed record AdminDisableTwoFactorResult(bool Removed);
