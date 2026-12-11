namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Safe, structured domain exception for AI Notebook endpoints.
/// Error codes and messages are explicitly curated for client display.
/// </summary>
public sealed class AiChatException : Exception
{
    public int StatusCode { get; }
    public string Code { get; }

    public AiChatException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }
}
