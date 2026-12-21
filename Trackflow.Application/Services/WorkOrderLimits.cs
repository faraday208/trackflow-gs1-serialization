namespace Trackflow.Application.Services;

/// <summary>
/// Optional capacity limits for work order creation. A property that is <c>null</c> means "no extra limit"; the
/// built-in maximum quantity of 10,000 per work order always applies on top of <see cref="MaxQuantity"/>.
/// </summary>
/// <param name="MaxQuantity">Largest quantity of one work order (never above the built-in 10,000).</param>
/// <param name="MaxLiveWorkOrders">Largest number of work orders that are not deleted.</param>
/// <param name="MaxStoredSerialNumbers">Largest number of serial numbers in the database, soft-deleted ones included.</param>
public sealed record WorkOrderLimits(int? MaxQuantity = null, int? MaxLiveWorkOrders = null, int? MaxStoredSerialNumbers = null)
{
    public static WorkOrderLimits None { get; } = new();
}
