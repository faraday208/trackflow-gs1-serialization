using Microsoft.AspNetCore.Mvc;

namespace Trackflow.API.Hosting;

/// <summary>Writes the same <c>application/problem+json</c> body the rest of the API uses, with an optional Retry-After.</summary>
internal static class ProblemResponses
{
    public static async Task WriteAsync(
        HttpContext context, int status, string title, string detail, TimeSpan? retryAfter = null)
    {
        context.Response.StatusCode = status;
        if (retryAfter is { } wait)
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString();

        await context.Response.WriteAsJsonAsync(
            new ProblemDetails { Status = status, Title = title, Detail = detail },
            options: null,
            contentType: "application/problem+json",
            context.RequestAborted);
    }
}
