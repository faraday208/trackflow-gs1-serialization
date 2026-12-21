using System.ComponentModel;
using System.Text.Json.Serialization;
using Trackflow.Shared.Enums;

namespace Trackflow.Shared.DTOs;

public sealed record WorkOrderDto
{
    public Guid Id { get; init; }
    public Guid ProductId { get; init; }
    public string ProductName { get; init; } = string.Empty;
    public string GTIN { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public string LotNumber { get; init; } = string.Empty;
    /// <summary>Calendar date (yyyy-MM-dd, GS1 AI 17), not an instant: it has no time or time zone.</summary>
    public DateOnly ExpiryDate { get; init; }
    public WorkOrderStatus Status { get; init; }
    public int BoxCapacity { get; init; }
    public int PalletCapacity { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record CreateWorkOrderDto
{
    public required Guid ProductId { get; init; }
    public required int Quantity { get; init; }
    public required string LotNumber { get; init; }
    /// <summary>Calendar date (yyyy-MM-dd, GS1 AI 17), not an instant: it has no time or time zone.</summary>
    public required DateOnly ExpiryDate { get; init; }
    [DefaultValue(1)]
    public int SerialStart { get; init; } = 1;
    [DefaultValue(10)]
    public int BoxCapacity { get; init; } = 10;
    [DefaultValue(10)]
    public int PalletCapacity { get; init; } = 10;
}

public sealed record WorkOrderDetailDto
{
    public Guid Id { get; init; }
    public int Quantity { get; init; }
    public string LotNumber { get; init; } = string.Empty;
    /// <summary>Calendar date (yyyy-MM-dd, GS1 AI 17), not an instant: it has no time or time zone.</summary>
    public DateOnly ExpiryDate { get; init; }
    public WorkOrderStatus Status { get; init; }
    public int BoxCapacity { get; init; }
    public int PalletCapacity { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    public ProductDto Product { get; init; } = null!;
    public CustomerDto Customer { get; init; } = null!;
    public List<SerialNumberDto> SerialNumbers { get; init; } = new();
    public List<PackingUnitDto> PackingUnits { get; init; } = new();

    public int TotalSerials { get; init; }
    public int AggregatedSerials { get; init; }
    public int TotalBoxes { get; init; }
    public int TotalPallets { get; init; }
}

public sealed record SerialNumberDto
{
    public Guid Id { get; init; }
    public string Serial { get; init; } = string.Empty;
    public SerialNumberStatus Status { get; init; }
    [JsonPropertyName("gs1Barcode")]
    public string GS1Barcode { get; init; } = string.Empty;
    public Guid? PackingUnitId { get; init; }
}

public sealed record PackingUnitDto
{
    public Guid Id { get; init; }
    public PackingUnitType Type { get; init; }
    public string SSCC { get; init; } = string.Empty;
    public Guid? ParentId { get; init; }
    public int ItemCount { get; init; }
    public List<PackingUnitDto> Children { get; init; } = new();
}

/// <summary>One box or pallet with everything a label needs: its place in the hierarchy and its contents.</summary>
public sealed record PackingUnitDetailDto
{
    public Guid Id { get; init; }
    public PackingUnitType Type { get; init; }
    public string SSCC { get; init; } = string.Empty;
    public Guid? ParentId { get; init; }
    public Guid WorkOrderId { get; init; }
    /// <summary>Box: number of serials in it; pallet: number of boxes on it.</summary>
    public int ItemCount { get; init; }
    /// <summary>Pallet: its boxes (same shape as the children in the work order detail). Empty for a box.</summary>
    public List<PackingUnitDto> Children { get; init; } = new();
    /// <summary>Box: the serial numbers in it, ordered by serial. Empty for a pallet.</summary>
    public List<SerialNumberDto> SerialNumbers { get; init; } = new();
}

public sealed record AggregationResultDto
{
    public Guid WorkOrderId { get; init; }
    public int TotalSerials { get; init; }
    public int TotalBoxes { get; init; }
    public int TotalPallets { get; init; }
    public int BoxCapacity { get; init; }
    public int PalletCapacity { get; init; }
}
