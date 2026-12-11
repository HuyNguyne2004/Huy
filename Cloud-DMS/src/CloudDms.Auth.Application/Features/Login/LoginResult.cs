using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Features.Login;

public sealed record LoginResult
{
    public SessionTokens? Tokens { get; init; }
    public string? PendingToken { get; init; }
    public bool IsCompleted => Tokens is not null;
    // Convenience for callers that already know it completed (existing test assertions use result.UserId).
    public Guid UserId => Tokens!.UserId;

    public static LoginResult Completed(SessionTokens tokens) => new() { Tokens = tokens };
    public static LoginResult TwoFactorRequired(string pendingToken) => new() { PendingToken = pendingToken };
}
