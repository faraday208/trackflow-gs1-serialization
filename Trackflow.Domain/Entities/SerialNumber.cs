using Trackflow.Shared.Enums;

namespace Trackflow.Domain.Entities;

public class SerialNumber : BaseEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid? PackingUnitId { get; set; }
    public string Serial { get; set; } = string.Empty;
    public SerialNumberStatus Status { get; set; } = SerialNumberStatus.Generated;
    public string GS1Barcode { get; set; } = string.Empty;

    /// <summary>UTC time the printer printed this serial (ms precision); null while it has not been printed. Source of the EPCIS commissioning event.</summary>
    public DateTime? PrintedAt { get; set; }

    /// <summary>UTC time the camera verified or rejected this serial (ms precision); null while it has not been inspected. Source of the EPCIS inspection event.</summary>
    public DateTime? InspectedAt { get; set; }

    // Navigation
    public WorkOrder WorkOrder { get; set; } = null!;
    public PackingUnit? PackingUnit { get; set; }

    /// <summary>Current UTC time truncated to whole milliseconds, the precision EPCIS event times are exported with.</summary>
    public static DateTime NowUtcMs()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    /// <summary>Returns the serial to the state it had before printing (workflow starts over): status Generated, no step timestamps, no packing unit.</summary>
    public void ResetToGenerated()
    {
        Status = SerialNumberStatus.Generated;
        PrintedAt = null;
        InspectedAt = null;
        PackingUnitId = null;
    }
}
