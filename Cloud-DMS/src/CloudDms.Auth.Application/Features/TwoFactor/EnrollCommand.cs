using MediatR;

namespace CloudDms.Auth.Application.Features.TwoFactor;

public sealed record EnrollCommand(Guid UserId) : IRequest<EnrollResult>;

public sealed record EnrollResult(string SecretBase32, string OtpAuthUri);
