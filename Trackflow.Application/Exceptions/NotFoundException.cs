namespace Trackflow.Application.Exceptions;

/// <summary>
/// The resource addressed by the request route does not exist (or is soft-deleted). The API answers 404 with the
/// message as the problem details <c>detail</c>, so the message must be safe to show to a client.
/// </summary>
public sealed class NotFoundException : Exception
{
    public NotFoundException(string message)
        : base(message)
    {
    }
}
