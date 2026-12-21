namespace Trackflow.Application.Exceptions;

/// <summary>
/// The request itself is invalid: a malformed or out-of-range value, or a resource referenced in the request body
/// that does not exist. Repeating the same request can never succeed. The API answers 400 with the message as the
/// problem details <c>detail</c>, so the message must be safe to show to a client.
/// </summary>
public sealed class InvalidRequestException : Exception
{
    public InvalidRequestException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
