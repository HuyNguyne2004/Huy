using MediatR;
namespace CloudDms.Auth.Application.Features.Password;
public sealed record ChangePasswordCommand(Guid UserId, string CurrentPassword, string NewPassword) : IRequest<ChangePasswordResult>;
public sealed record ChangePasswordResult(string? ErrorCode);
