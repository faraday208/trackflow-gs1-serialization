using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Web.Model;

/// <summary>The work order the panel opens with: one that went through the whole line, so the hierarchy has something to show.</summary>
public static class FeaturedOrder
{
    public static WorkOrderDto? Pick(IReadOnlyList<WorkOrderDto> orders) =>
        orders.FirstOrDefault(o => o.Status == WorkOrderStatus.Completed) ?? orders.FirstOrDefault();
}
