namespace Trackflow.Application.Exceptions;

/// <summary>
/// The request is valid but conflicts with the current state (a duplicate key, a parent that still has children, an
/// entity in a state that does not allow the operation). The same request may succeed once the state changed. The API
/// answers 409 with the message as the problem details <c>detail</c>, so the message must be safe to show to a client.
/// </summary>
public sealed class ConflictException : Exception
{
    public ConflictException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
