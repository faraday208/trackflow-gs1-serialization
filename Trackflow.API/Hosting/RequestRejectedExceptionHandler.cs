using Microsoft.AspNetCore.Diagnostics;

namespace Trackflow.API.Hosting;

/// <summary>
/// Kestrel rejects a request it cannot accept (most visibly a body above <c>Limits:MaxRequestBodyBytes</c>) by throwing a
/// <see cref="BadHttpRequestException"/> while the body is read inside the controller. Without this handler the exception
/// handler middleware would turn it into a 500; the client's mistake is answered with Kestrel's own status
/// (413 for a body that is too large) and a problem details body. Registered only when a body limit is configured.
/// </summary>
public sealed class RequestRejectedExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not BadHttpRequestException bad)
            return false;

        await ProblemResponses.WriteAsync(
            httpContext,
            bad.StatusCode,
            bad.StatusCode == StatusCodes.Status413PayloadTooLarge ? "Payload Too Large" : "Bad Request",
            bad.Message);
        return true;
    }
}
