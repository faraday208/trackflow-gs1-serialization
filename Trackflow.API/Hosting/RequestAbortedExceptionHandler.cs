using Microsoft.AspNetCore.Diagnostics;

namespace Trackflow.API.Hosting;

/// <summary>
/// A client that disconnects cancels <see cref="HttpContext.RequestAborted"/>, and the token flows down to the database
/// calls. Which exception that ends in depends on the provider: Microsoft.Data.Sqlite and the framework throw an
/// <see cref="OperationCanceledException"/> (the exception handler middleware already answers 499 for it itself), but
/// SqlClient reports a cancelled command as a <c>SqlException</c> ("Operation cancelled by user"), which EF Core wraps in a
/// <see cref="Microsoft.EntityFrameworkCore.DbUpdateException"/> when it happens during a save. The exception type is
/// therefore deliberately not inspected: when the request is aborted, nobody is left to read an error, so whatever
/// the pipeline threw is the end of an abandoned request and not a server fault.
/// <para>
/// It answers 499 (Client Closed Request, if the response has not started) and logs one line at Information that names
/// the exception type and the path, without a stack trace. Returning true also keeps the exception handler middleware
/// from logging the exception as an unhandled error. When the request is not aborted this handler returns false and the
/// other handlers and the default 500 apply.
/// </para>
/// </summary>
public sealed class RequestAbortedExceptionHandler : IExceptionHandler
{
    private readonly ILogger<RequestAbortedExceptionHandler> _logger;

    public RequestAbortedExceptionHandler(ILogger<RequestAbortedExceptionHandler> logger)
    {
        _logger = logger;
    }

    public ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!httpContext.RequestAborted.IsCancellationRequested)
            return ValueTask.FromResult(false);

        if (!httpContext.Response.HasStarted)
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;

        _logger.LogInformation(
            "Request aborted by the client; {ExceptionType} ended it: {Method} {Path}",
            exception.GetType().Name, httpContext.Request.Method, httpContext.Request.Path.Value);
        return ValueTask.FromResult(true);
    }
}
