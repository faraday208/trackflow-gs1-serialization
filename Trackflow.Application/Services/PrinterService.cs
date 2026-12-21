using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Trackflow.Application.Exceptions;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

/// <summary>
/// Printer simulation service
/// - 98% success rate
/// - Random 50-150ms delay
/// </summary>
public class PrinterService
{
    private readonly AppDbContext _context;
    private readonly ILogger<PrinterService> _logger;
    private readonly Random _random = new();
    private const double SuccessRate = 0.98;

    public PrinterService(AppDbContext context, ILogger<PrinterService> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>
    /// Prints a single serial number
    /// </summary>
    public async Task<PrintResult> PrintAsync(Guid serialNumberId, DateTime? printedAt = null, CancellationToken cancellationToken = default)
    {
        var serial = await _context.SerialNumbers
            .FirstOrDefaultAsync(s => s.Id == serialNumberId, cancellationToken);

        if (serial == null)
        {
            return new PrintResult
            {
                SerialNumberId = serialNumberId,
                Success = false,
                Message = "Serial number not found",
                PrintedAt = DateTime.UtcNow
            };
        }

        if (serial.Status != SerialNumberStatus.Generated)
        {
            return new PrintResult
            {
                SerialNumberId = serialNumberId,
                Success = false,
                Message = $"Serial number cannot be printed in its current status: {serial.Status}",
                PrintedAt = DateTime.UtcNow
            };
        }

        // Simulation: 50-150ms delay
        var delay = _random.Next(50, 151);
        await Task.Delay(delay, cancellationToken);

        // Simulation: 98% success rate
        var isSuccess = _random.NextDouble() < SuccessRate;

        if (isSuccess)
        {
            serial.Status = SerialNumberStatus.Printed;
            serial.PrintedAt = printedAt ?? SerialNumber.NowUtcMs();
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Serial number printed: {Serial} ({Delay}ms)", serial.Serial, delay);

            return new PrintResult
            {
                SerialNumberId = serialNumberId,
                Success = true,
                Message = "Print successful",
                PrintedAt = DateTime.UtcNow
            };
        }

        _logger.LogWarning("Printer error (simulated): {Serial}", serial.Serial);

        return new PrintResult
        {
            SerialNumberId = serialNumberId,
            Success = false,
            Message = "Printer error (simulated)",
            PrintedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Prints the serial numbers of a work order in batch
    /// </summary>
    public async Task<PrintBatchResult> PrintBatchAsync(Guid workOrderId, int? count = null, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .Include(w => w.SerialNumbers)
            .FirstOrDefaultAsync(w => w.Id == workOrderId, cancellationToken);

        if (workOrder == null)
            throw new NotFoundException("Work order not found");

        // Take only serials in Generated status
        var serialsToPrint = workOrder.SerialNumbers
            .Where(s => s.Status == SerialNumberStatus.Generated)
            .OrderBy(s => s.Serial)
            .ToList();

        if (count.HasValue && count.Value > 0)
        {
            serialsToPrint = serialsToPrint.Take(count.Value).ToList();
        }

        // One timestamp for the whole batch, so the serials printed by one call form one EPCIS commissioning event
        var batchTime = SerialNumber.NowUtcMs();

        var result = new PrintBatchResult
        {
            Total = serialsToPrint.Count,
            Details = new List<PrintResult>()
        };

        _logger.LogInformation("Batch print started: {WorkOrderId}, {Count} items", workOrderId, serialsToPrint.Count);

        foreach (var serial in serialsToPrint)
        {
            var printResult = await PrintAsync(serial.Id, batchTime, cancellationToken);
            result.Details.Add(printResult);

            if (printResult.Success)
                result.Printed++;
            else
                result.Failed++;
        }

        _logger.LogInformation("Batch print completed: {Printed} succeeded, {Failed} failed",
            result.Printed, result.Failed);

        return result;
    }
}
