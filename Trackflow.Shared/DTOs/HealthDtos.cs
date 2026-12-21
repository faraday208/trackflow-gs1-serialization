namespace Trackflow.Shared.DTOs;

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
