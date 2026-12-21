using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Trackflow.Infrastructure.Data;

namespace Trackflow.API.Hosting;

/// <summary>
/// Turns a <see cref="ConcurrencyConflictException"/> (a request that lost a race and ran out of internal retries)
/// into HTTP 409 Conflict with a problem details body, so no client ever sees a 500 for it.
/// </summary>
public sealed class ConcurrencyConflictExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not ConcurrencyConflictException)
            return false;

        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        await httpContext.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Conflict",
                Detail = exception.Message
            },
            options: null,
            contentType: "application/problem+json",
            cancellationToken);
        return true;
    }
}
