using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Login;

public sealed record VerifyTwoFactorCommand(string PendingToken, string TotpCode) : IRequest<SessionTokens>;
