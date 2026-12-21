using Trackflow.API.Hosting;

namespace Trackflow.API.Demo;

/// <summary>
/// Puts every request behind <see cref="DemoResetGate"/>. While the daily reset swaps the database the answer is a clean
/// 503 with Retry-After, never a 500 or a half-built database. The liveness probe stays outside the gate: the process is
/// alive during a reset, and a restart would only make things worse.
/// </summary>
public sealed class DemoResetMiddleware
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private readonly RequestDelegate _next;
    private readonly DemoResetGate _gate;

    public DemoResetMiddleware(RequestDelegate next, DemoResetGate gate)
    {
        _next = next;
        _gate = gate;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/health/live"))
        {
            await _next(context);
            return;
        }

        if (!_gate.TryEnter())
        {
            await ProblemResponses.WriteAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "Service Unavailable",
                "The demo data is being reset. Please retry in a few seconds.",
                RetryAfter);
            return;
        }

        try
        {
            await _next(context);
        }
        finally
        {
            _gate.Exit();
        }
    }
}
