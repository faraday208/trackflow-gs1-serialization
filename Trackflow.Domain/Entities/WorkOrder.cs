using Trackflow.Shared.Enums;

namespace Trackflow.Domain.Entities;

public class WorkOrder : BaseEntity
{
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public string LotNumber { get; set; } = string.Empty;
    public DateTime ExpiryDate { get; set; }
    public int SerialStart { get; set; }
    public WorkOrderStatus Status { get; set; } = WorkOrderStatus.Created;
    public int BoxCapacity { get; set; } = 10;
    public int PalletCapacity { get; set; } = 10;

    // Navigation
    public Product Product { get; set; } = null!;
    public ICollection<SerialNumber> SerialNumbers { get; set; } = new List<SerialNumber>();
    public ICollection<PackingUnit> PackingUnits { get; set; } = new List<PackingUnit>();
}
