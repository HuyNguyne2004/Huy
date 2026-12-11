using MediatR;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed record DisableCommand(Guid UserId, string Code) : IRequest<DisableResult>;

public sealed record DisableResult(bool Success, string? ErrorCode = null);
