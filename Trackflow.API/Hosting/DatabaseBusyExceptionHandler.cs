using Microsoft.AspNetCore.Diagnostics;
using Trackflow.Infrastructure.Data;

namespace Trackflow.API.Hosting;

/// <summary>
/// A request whose SQLite write could not get the write lock within the busy timeout ("database is locked") is a
/// transient overload, not a server fault: it answers 503 with Retry-After instead of 500. (Writes that go through the
/// parent lock are retried and end in 409 via <see cref="Trackflow.API.ConcurrencyConflictExceptionHandler"/> instead.)
/// </summary>
public sealed class DatabaseBusyExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!SqliteBusy.IsBusy(exception))
            return false;

        await ProblemResponses.WriteAsync(
            httpContext,
            StatusCodes.Status503ServiceUnavailable,
            "Service Unavailable",
            "The database is busy. Please retry.",
            TimeSpan.FromSeconds(1));
        return true;
    }
}
