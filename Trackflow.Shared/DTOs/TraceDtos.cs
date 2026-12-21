using System.Text.Json.Serialization;
using Trackflow.Shared.Enums;

namespace Trackflow.Shared.DTOs;

/// <summary>Answer of <c>GET /api/trace</c>: what the code was taken for and every place it was found.</summary>
public sealed record TraceResultDto
{
    /// <summary>
    /// The query in its normal form: the 18 SSCC digits, the serial number, or the element string as <c>(AI)value</c> pairs
    /// (GS separators and the symbology identifier removed).
    /// </summary>
    public string Query { get; init; } = string.Empty;
    public TraceCodeKind Kind { get; init; }
    /// <summary>Newest work order first. Empty when the code is well formed but nothing carries it.</summary>
    public List<TraceMatchDto> Matches { get; init; } = new();
    /// <summary>True when more places carry the code than <see cref="Matches"/> lists (the list is capped).</summary>
    public bool Truncated { get; init; }
}

/// <summary>One place a code was found, with the whole chain above it: work order, product, customer, pallet and box.</summary>
public sealed record TraceMatchDto
{
    /// <summary>The level the code itself identifies.</summary>
    public TraceMatchLevel Level { get; init; }
    public TraceWorkOrderDto WorkOrder { get; init; } = null!;
    public TraceProductDto Product { get; init; } = null!;
    public TraceCustomerDto Customer { get; init; } = null!;
    /// <summary>The pallet the match is on or in; null when it is not on a pallet.</summary>
    public TraceUnitDto? Pallet { get; init; }
    /// <summary>The box the match is or is in; null for a pallet match and for a serial that is in no box.</summary>
    public TraceUnitDto? Box { get; init; }
    /// <summary>The unit itself; set for a serial match only.</summary>
    public TraceSerialDto? Serial { get; init; }
}

public sealed record TraceWorkOrderDto
{
    public Guid Id { get; init; }
    public string LotNumber { get; init; } = string.Empty;
    /// <summary>Calendar date (yyyy-MM-dd, GS1 AI 17), not an instant: it has no time or time zone.</summary>
    public DateOnly ExpiryDate { get; init; }
    public WorkOrderStatus Status { get; init; }
}

public sealed record TraceProductDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string GTIN { get; init; } = string.Empty;
}

public sealed record TraceCustomerDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string GLN { get; init; } = string.Empty;
}

/// <summary>A box or pallet in a trace chain.</summary>
public sealed record TraceUnitDto
{
    public Guid Id { get; init; }
    public string SSCC { get; init; } = string.Empty;
    /// <summary>Box: number of serials in it; pallet: number of boxes on it.</summary>
    public int ItemCount { get; init; }
}

/// <summary>A serial number (one unit) in a trace chain.</summary>
public sealed record TraceSerialDto
{
    public Guid Id { get; init; }
    public string Serial { get; init; } = string.Empty;
    public SerialNumberStatus Status { get; init; }
    [JsonPropertyName("gs1Barcode")]
    public string GS1Barcode { get; init; } = string.Empty;
}
