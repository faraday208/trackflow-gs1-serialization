namespace Trackflow.Shared.DTOs;

/// <summary>
/// Result of printing a single serial number
/// </summary>
public sealed record PrintResult
{
    public Guid SerialNumberId { get; init; }
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public DateTimeOffset PrintedAt { get; init; }
}

/// <summary>
/// Result of a batch print
/// </summary>
public sealed record PrintBatchResult
{
    public int Total { get; init; }
    public int Printed { get; init; }
    public int Failed { get; init; }
    public List<PrintResult> Details { get; init; } = new();
}

/// <summary>
/// Result of verifying a single serial number
/// </summary>
public sealed record VerifyResult
{
    public Guid SerialNumberId { get; init; }
    public bool Success { get; init; }
    public string ScannedBarcode { get; init; } = string.Empty;
    public string ExpectedBarcode { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Result of a batch verification
/// </summary>
public sealed record VerifyBatchResult
{
    public int Total { get; init; }
    public int Verified { get; init; }
    public int Rejected { get; init; }
    public List<VerifyResult> Details { get; init; } = new();
}

/// <summary>
/// Production status statistics
/// </summary>
public sealed record ProductionStatus
{
    public Guid WorkOrderId { get; init; }
    public int TotalSerials { get; init; }
    public int Generated { get; init; }
    public int Printed { get; init; }
    public int Verified { get; init; }
    public int Rejected { get; init; }
    public int Aggregated { get; init; }
    public bool IsRunning { get; init; }
}

/// <summary>
/// PLC status
/// </summary>
public sealed record PLCStatus
{
    public Guid WorkOrderId { get; init; }
    public bool IsRunning { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? StoppedAt { get; init; }
    public string Message { get; init; } = string.Empty;
}
