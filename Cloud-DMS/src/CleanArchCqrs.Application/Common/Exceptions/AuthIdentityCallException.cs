namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Auth service returned a 4xx response with a structured error code in the body.
/// Callers should surface this code to the client rather than a generic error.
/// </summary>
public sealed class AuthIdentityCallException : Exception
{
    public string ErrorCode { get; }

    public AuthIdentityCallException(string errorCode)
        : base($"Auth service call failed with error code: {errorCode}")
        => ErrorCode = errorCode;
}
