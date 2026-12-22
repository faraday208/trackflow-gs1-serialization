using Trackflow.Shared.Enums;

namespace Trackflow.Shared.DTOs;

/// <summary>Counts over everything that is not deleted: work orders by status, serial numbers, boxes and pallets.</summary>
public sealed record StatsDto
{
    public int WorkOrders { get; init; }
    public int WorkOrdersCreated { get; init; }
    public int WorkOrdersInProgress { get; init; }
    public int WorkOrdersCompleted { get; init; }
    public int WorkOrdersCancelled { get; init; }

    /// <summary>Serial numbers generated, whatever their status.</summary>
    public int SerialNumbers { get; init; }
    /// <summary>Serial numbers that sit in a box.</summary>
    public int Aggregated { get; init; }
    /// <summary>Serial numbers whose last camera check failed and that nobody has checked again yet.</summary>
    public int Rejected { get; init; }
    public int Boxes { get; init; }
    public int Pallets { get; init; }
}
