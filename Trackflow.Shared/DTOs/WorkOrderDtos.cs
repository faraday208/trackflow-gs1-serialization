using System.Text.Json.Serialization;
using Trackflow.Shared.Enums;

namespace Trackflow.Shared.DTOs;

public class WorkOrderDto
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string GTIN { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string LotNumber { get; set; } = string.Empty;
    public DateTime ExpiryDate { get; set; }
    public WorkOrderStatus Status { get; set; }
    public int BoxCapacity { get; set; }
    public int PalletCapacity { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CreateWorkOrderDto
{
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public string LotNumber { get; set; } = string.Empty;
    public DateTime ExpiryDate { get; set; }
    public int SerialStart { get; set; } = 1;
    public int BoxCapacity { get; set; } = 10;
    public int PalletCapacity { get; set; } = 10;
}

public class WorkOrderDetailDto
{
    public Guid Id { get; set; }
    public int Quantity { get; set; }
    public string LotNumber { get; set; } = string.Empty;
    public DateTime ExpiryDate { get; set; }
    public WorkOrderStatus Status { get; set; }
    public int BoxCapacity { get; set; }
    public int PalletCapacity { get; set; }
    public DateTime CreatedAt { get; set; }

    public ProductDto Product { get; set; } = null!;
    public CustomerDto Customer { get; set; } = null!;
    public List<SerialNumberDto> SerialNumbers { get; set; } = new();
    public List<PackingUnitDto> PackingUnits { get; set; } = new();

    public int TotalSerials { get; set; }
    public int AggregatedSerials { get; set; }
    public int TotalBoxes { get; set; }
    public int TotalPallets { get; set; }
}

public class SerialNumberDto
{
    public Guid Id { get; set; }
    public string Serial { get; set; } = string.Empty;
    public SerialNumberStatus Status { get; set; }
    [JsonPropertyName("gs1Barcode")]
    public string GS1Barcode { get; set; } = string.Empty;
    public Guid? PackingUnitId { get; set; }
}

public class PackingUnitDto
{
    public Guid Id { get; set; }
    public PackingUnitType Type { get; set; }
    public string SSCC { get; set; } = string.Empty;
    public Guid? ParentId { get; set; }
    public int ItemCount { get; set; }
    public List<PackingUnitDto> Children { get; set; } = new();
}

public class AggregationResultDto
{
    public Guid WorkOrderId { get; set; }
    public int TotalSerials { get; set; }
    public int TotalBoxes { get; set; }
    public int TotalPallets { get; set; }
    public int BoxCapacity { get; set; }
    public int PalletCapacity { get; set; }
}
