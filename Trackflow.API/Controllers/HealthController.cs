using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Tags("Health")]
public class HealthController : ControllerBase
{
    private readonly HealthCheckService _healthCheckService;

    public HealthController(HealthCheckService healthCheckService)
    {
        _healthCheckService = healthCheckService;
    }

    /// <summary>
    /// Checks the health of all services (API + database)
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetHealth(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(cancellationToken);
        var dto = MapToDto(report);

        return report.Status == HealthStatus.Healthy
            ? Ok(dto)
            : StatusCode(503, dto);
    }

    /// <summary>
    /// Readiness probe - is the application ready to serve traffic? (includes the database connection)
    /// </summary>
    [HttpGet("ready")]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetReadiness(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(
            predicate: check => check.Tags.Contains("ready"),
            cancellationToken: cancellationToken);

        var dto = MapToDto(report);

        return report.Status == HealthStatus.Healthy
            ? Ok(dto)
            : StatusCode(503, dto);
    }

    /// <summary>
    /// Liveness probe - is the application running? (API check only)
    /// </summary>
    [HttpGet("live")]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLiveness(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(
            predicate: check => check.Tags.Contains("api"),
            cancellationToken: cancellationToken);

        return Ok(MapToDto(report));
    }

    /// <summary>
    /// Checks the database connection status
    /// </summary>
    [HttpGet("database")]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HealthReportDto), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetDatabaseHealth(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(
            predicate: check => check.Tags.Contains("db"),
            cancellationToken: cancellationToken);

        var dto = MapToDto(report);

        return report.Status == HealthStatus.Healthy
            ? Ok(dto)
            : StatusCode(503, dto);
    }

    private static HealthReportDto MapToDto(HealthReport report)
    {
        return new HealthReportDto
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
        };
    }
}

public sealed record HealthReportDto
{
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; }
    public string TotalDuration { get; init; } = string.Empty;
    public List<HealthCheckDto> Checks { get; init; } = new();
}

public sealed record HealthCheckDto
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Duration { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? Exception { get; init; }
    public List<string> Tags { get; init; } = new();
}
