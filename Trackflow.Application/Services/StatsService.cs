using Microsoft.EntityFrameworkCore;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

public class StatsService
{
    private readonly AppDbContext _context;

    public StatsService(AppDbContext context)
    {
        _context = context;
    }

    /// <summary>Three grouped counts (work orders by status, serials by status, packing units by type); deleted rows are not counted.</summary>
    public async Task<StatsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var orders = await _context.WorkOrders
            .GroupBy(w => w.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var serials = await _context.SerialNumbers
            .GroupBy(s => new { s.Status, Packed = s.PackingUnitId != null })
            .Select(g => new { g.Key.Status, g.Key.Packed, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var units = await _context.PackingUnits
            .GroupBy(p => p.Type)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int Orders(WorkOrderStatus status) => orders.Where(o => o.Status == status).Sum(o => o.Count);

        return new StatsDto
        {
            WorkOrders = orders.Sum(o => o.Count),
            WorkOrdersCreated = Orders(WorkOrderStatus.Created),
            WorkOrdersInProgress = Orders(WorkOrderStatus.InProgress),
            WorkOrdersCompleted = Orders(WorkOrderStatus.Completed),
            WorkOrdersCancelled = Orders(WorkOrderStatus.Cancelled),
            SerialNumbers = serials.Sum(s => s.Count),
            Aggregated = serials.Where(s => s.Packed).Sum(s => s.Count),
            Rejected = serials.Where(s => s.Status == SerialNumberStatus.Rejected).Sum(s => s.Count),
            Boxes = units.Where(u => u.Type == PackingUnitType.Box).Sum(u => u.Count),
            Pallets = units.Where(u => u.Type == PackingUnitType.Pallet).Sum(u => u.Count)
        };
    }
}
