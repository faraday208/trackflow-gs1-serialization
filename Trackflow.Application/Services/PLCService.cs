using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Trackflow.Application.Exceptions;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

/// <summary>
/// PLC simulation service
/// - Start/stop the production line
/// - Pallet complete signal
/// - Simulated through logging
/// </summary>
public class PLCService
{
    private readonly AppDbContext _context;
    private readonly ILogger<PLCService> _logger;

    // In-memory state tracking (a real application would use Redis or a database)
    private static readonly Dictionary<Guid, PLCStatus> _plcStates = new();
    private static readonly object _lock = new();

    public PLCService(AppDbContext context, ILogger<PLCService> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>
    /// Starts the production line
    /// </summary>
    public async Task<PLCStatus> StartProductionAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .FirstOrDefaultAsync(w => w.Id == workOrderId, cancellationToken);

        if (workOrder == null)
            throw new NotFoundException("Work order not found");

        if (workOrder.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
            throw new ConflictException($"Production cannot be started: the work order is {workOrder.Status}");

        lock (_lock)
        {
            if (_plcStates.TryGetValue(workOrderId, out var existingState) && existingState.IsRunning)
            {
                _logger.LogWarning("Production is already running: {WorkOrderId}", workOrderId);
                return existingState;
            }

            var status = new PLCStatus
            {
                WorkOrderId = workOrderId,
                IsRunning = true,
                StartedAt = DateTimeOffset.UtcNow,
                StoppedAt = null,
                Message = "Production line started"
            };

            _plcStates[workOrderId] = status;

            // Update the work order status
            workOrder.Status = WorkOrderStatus.InProgress;
            _context.SaveChanges();

            _logger.LogInformation("PLC: Production started - Work order: {WorkOrderId}, Lot: {LotNumber}",
                workOrderId, workOrder.LotNumber);

            return status;
        }
    }

    /// <summary>
    /// Stops the production line
    /// </summary>
    public async Task<PLCStatus> StopProductionAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .FirstOrDefaultAsync(w => w.Id == workOrderId, cancellationToken);

        if (workOrder == null)
            throw new NotFoundException("Work order not found");

        lock (_lock)
        {
            if (!_plcStates.TryGetValue(workOrderId, out var existingState) || !existingState.IsRunning)
            {
                _logger.LogWarning("Production is already stopped: {WorkOrderId}", workOrderId);
                return new PLCStatus
                {
                    WorkOrderId = workOrderId,
                    IsRunning = false,
                    Message = "Production is already stopped"
                };
            }

            var stopped = existingState with
            {
                IsRunning = false,
                StoppedAt = DateTimeOffset.UtcNow,
                Message = "Production line stopped"
            };
            _plcStates[workOrderId] = stopped;

            _logger.LogInformation("PLC: Production stopped - Work order: {WorkOrderId}, Duration: {Duration}",
                workOrderId, stopped.StoppedAt - stopped.StartedAt);

            return stopped;
        }
    }

    /// <summary>
    /// Gets the PLC status
    /// </summary>
    /// <exception cref="NotFoundException">The work order does not exist</exception>
    public async Task<PLCStatus> GetStatusAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        if (!await _context.WorkOrders.AnyAsync(w => w.Id == workOrderId, cancellationToken))
            throw new NotFoundException("Work order not found");

        lock (_lock)
        {
            if (_plcStates.TryGetValue(workOrderId, out var status))
            {
                return status;
            }

            return new PLCStatus
            {
                WorkOrderId = workOrderId,
                IsRunning = false,
                Message = "Production has not been started"
            };
        }
    }

    /// <summary>
    /// Pallet complete signal
    /// </summary>
    /// <exception cref="NotFoundException">The pallet does not exist</exception>
    public async Task<bool> PalletCompleteSignalAsync(Guid palletId, CancellationToken cancellationToken = default)
    {
        var pallet = await _context.PackingUnits
            .Include(p => p.WorkOrder)
            .FirstOrDefaultAsync(p => p.Id == palletId && p.Type == PackingUnitType.Pallet, cancellationToken);

        if (pallet == null)
        {
            _logger.LogWarning("PLC: Pallet not found: {PalletId}", palletId);
            throw new NotFoundException("Pallet not found");
        }

        _logger.LogInformation("PLC: Pallet complete signal - Pallet: {PalletId}, SSCC: {SSCC}, Work order: {WorkOrderId}",
            palletId, pallet.SSCC, pallet.WorkOrderId);

        // Simulation: signal sent successfully
        return true;
    }

    /// <summary>
    /// Production status statistics
    /// </summary>
    public async Task<ProductionStatus> GetProductionStatusAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .Include(w => w.SerialNumbers)
            .FirstOrDefaultAsync(w => w.Id == workOrderId, cancellationToken);

        if (workOrder == null)
            throw new NotFoundException("Work order not found");

        var serials = workOrder.SerialNumbers;
        var isRunning = false;

        lock (_lock)
        {
            if (_plcStates.TryGetValue(workOrderId, out var state))
            {
                isRunning = state.IsRunning;
            }
        }

        return new ProductionStatus
        {
            WorkOrderId = workOrderId,
            TotalSerials = serials.Count,
            Generated = serials.Count(s => s.Status == SerialNumberStatus.Generated),
            Printed = serials.Count(s => s.Status == SerialNumberStatus.Printed),
            Verified = serials.Count(s => s.Status == SerialNumberStatus.Verified),
            Rejected = serials.Count(s => s.Status == SerialNumberStatus.Rejected),
            Aggregated = serials.Count(s => s.Status == SerialNumberStatus.Aggregated),
            IsRunning = isRunning
        };
    }
}
