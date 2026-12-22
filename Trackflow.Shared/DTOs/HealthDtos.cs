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

/// <summary>What a client needs to describe this deployment: version, demo mode and whether writing needs an API key.</summary>
public sealed record MetaDto
{
    public string Version { get; init; } = string.Empty;
    public bool Demo { get; init; }
    /// <summary>When the next scheduled demo reset happens (UTC); null when demo mode is off or the reset is disabled.</summary>
    public DateTimeOffset? NextResetAt { get; init; }
    /// <summary>True when write requests need the <c>X-Api-Key</c> header; reading never does.</summary>
    public bool WriteProtected { get; init; }
    /// <summary>Whether visitors can sign in as the demo operator (create work orders, print, verify, pack) without the API key.</summary>
    public SignInInfoDto SignIn { get; init; } = new();
}
