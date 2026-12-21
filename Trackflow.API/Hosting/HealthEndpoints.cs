using System.Reflection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Hosting;

/// <summary>
/// The health check endpoints: the report is the Shared <see cref="HealthReportDto"/>, written with the JSON options of the
/// pipeline (camelCase, string enums), and described in the OpenAPI document: 200 when healthy, 503 otherwise.
/// </summary>
public static class HealthEndpoints
{
    public static void MapTrackflowHealthChecks(this IEndpointRouteBuilder app)
    {
        // /health - all checks
        MapProbe(app, "/health", new HealthCheckOptions { ResponseWriter = WriteReport },
            "Health of all services (API and database)");

        // /health/ready - only checks tagged "ready" (includes the database)
        MapProbe(app, "/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = WriteReport
        }, "Readiness probe: is the application ready to serve traffic? (includes the database)");

        // /health/live - API only (liveness probe)
        MapProbe(app, "/health/live", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("api"),
            ResponseWriter = WriteReport
        }, "Liveness probe: is the application running? (API check only)");
    }

    // GET is the documented endpoint. HEAD is mapped beside it and kept out of the OpenAPI document: uptime monitors
    // probe with HEAD, and it would only repeat every health operation in the document.
    private static void MapProbe(IEndpointRouteBuilder app, string pattern, HealthCheckOptions options, string summary)
    {
        Describe(app.MapHealthChecks(pattern, options), summary);
        app.MapHealthChecks(pattern, options)
            .WithMetadata(new HttpMethodMetadata([HttpMethods.Head]))
            .ExcludeFromDescription();
    }

    // The health check middleware is not a handler delegate, so the OpenAPI generator is given what it looks for as
    // metadata: the HTTP methods, a method to describe (it has no parameters and no return value of its own) and the
    // response types. The described endpoint answers GET; MapProbe adds HEAD next to it, and any other method is answered 405.
    private static void Describe(IEndpointConventionBuilder endpoint, string summary) => endpoint
        .WithTags("Health")
        .WithSummary(summary)
        .WithMetadata(
            new HttpMethodMetadata([HttpMethods.Get]),
            typeof(HealthEndpoints).GetMethod(nameof(Report), BindingFlags.NonPublic | BindingFlags.Static)!,
            new ProducesResponseTypeAttribute(typeof(HealthReportDto), StatusCodes.Status200OK, "application/json"),
            new ProducesResponseTypeAttribute(typeof(HealthReportDto), StatusCodes.Status503ServiceUnavailable, "application/json"));

    // Stands for the health check middleware in the OpenAPI document; never called
    private static void Report() { }

    private static Task WriteReport(HttpContext context, HealthReport report) =>
        context.Response.WriteAsJsonAsync(new HealthReportDto
        {
            Status = report.Status.ToString(),
            Timestamp = DateTimeOffset.UtcNow,
            TotalDuration = $"{report.TotalDuration.TotalMilliseconds:F2}ms",
            Checks = report.Entries.Select(e => new HealthCheckDto
            {
                Name = e.Key,
                Status = e.Value.Status.ToString(),
                Duration = $"{e.Value.Duration.TotalMilliseconds:F2}ms",
                Description = e.Value.Description,
                // Exception details stay in the server log; callers only learn that one occurred
                Exception = e.Value.Exception is null ? null : "See server logs",
                Tags = e.Value.Tags.ToList()
            }).ToList()
        });
}
