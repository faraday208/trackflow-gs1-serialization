using Trackflow.Shared.Enums;

namespace Trackflow.Domain.Entities;

public class SerialNumber : BaseEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid? PackingUnitId { get; set; }
    public string Serial { get; set; } = string.Empty;
    public SerialNumberStatus Status { get; set; } = SerialNumberStatus.Generated;
    public string GS1Barcode { get; set; } = string.Empty;

    // Navigation
    public WorkOrder WorkOrder { get; set; } = null!;
    public PackingUnit? PackingUnit { get; set; }
}
