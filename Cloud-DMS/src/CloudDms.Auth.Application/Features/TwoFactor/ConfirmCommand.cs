using MediatR;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed record ConfirmCommand(Guid UserId, string Code) : IRequest<ConfirmResult>;

public sealed record ConfirmResult(bool Success, string? ErrorCode = null);
