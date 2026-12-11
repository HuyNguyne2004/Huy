using CloudDms.Auth.Application.Features.Login;
using MediatR;
namespace CloudDms.Auth.Application.Features.Google;
public sealed record CompleteGoogleLoginCommand(string Code, string State, string CorrelationCookie) : IRequest<LoginResult>;
