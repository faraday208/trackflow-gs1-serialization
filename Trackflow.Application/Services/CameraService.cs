using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Trackflow.Application.Exceptions;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

/// <summary>
/// Camera simulation service
/// - 95% success rate
/// - Random 30-100ms delay
/// - GS1 barcode format check
/// </summary>
public class CameraService
{
    private readonly AppDbContext _context;
    private readonly ILogger<CameraService> _logger;
    private readonly Random _random = new();
    private const double SuccessRate = 0.95;

    public CameraService(AppDbContext context, ILogger<CameraService> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>
    /// Verifies a single serial number
    /// </summary>
    /// <exception cref="NotFoundException">The serial number does not exist</exception>
    public async Task<VerifyResult> VerifyAsync(Guid serialNumberId, DateTime? inspectedAt = null, CancellationToken cancellationToken = default)
    {
        var serial = await _context.SerialNumbers
            .FirstOrDefaultAsync(s => s.Id == serialNumberId, cancellationToken);

        if (serial == null)
            throw new NotFoundException("Serial number not found");

        if (serial.Status != SerialNumberStatus.Printed)
        {
            return new VerifyResult
            {
                SerialNumberId = serialNumberId,
                Success = false,
                ExpectedBarcode = serial.GS1Barcode,
                Message = $"Serial number cannot be verified in its current status: {serial.Status}"
            };
        }

        // Simulation: 30-100ms delay
        var delay = _random.Next(30, 101);
        await Task.Delay(delay, cancellationToken);

        // GS1 format check
        var isValidFormat = ValidateGS1Format(serial.GS1Barcode);
        if (!isValidFormat)
        {
            serial.Status = SerialNumberStatus.Rejected;
            serial.InspectedAt = inspectedAt ?? SerialNumber.NowUtcMs();
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogWarning("GS1 format error: {Serial}, Barcode: {Barcode}", serial.Serial, serial.GS1Barcode);

            return new VerifyResult
            {
                SerialNumberId = serialNumberId,
                Success = false,
                ScannedBarcode = serial.GS1Barcode,
                ExpectedBarcode = serial.GS1Barcode,
                Message = "GS1 format error"
            };
        }

        // Simulation: 95% success rate
        var isSuccess = _random.NextDouble() < SuccessRate;

        if (isSuccess)
        {
            serial.Status = SerialNumberStatus.Verified;
            serial.InspectedAt = inspectedAt ?? SerialNumber.NowUtcMs();
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Serial number verified: {Serial} ({Delay}ms)", serial.Serial, delay);

            return new VerifyResult
            {
                SerialNumberId = serialNumberId,
                Success = true,
                ScannedBarcode = serial.GS1Barcode,
                ExpectedBarcode = serial.GS1Barcode,
                Message = "Verification successful"
            };
        }

        // Simulation: read error
        serial.Status = SerialNumberStatus.Rejected;
        serial.InspectedAt = inspectedAt ?? SerialNumber.NowUtcMs();
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogWarning("Camera read error (simulated): {Serial}", serial.Serial);

        return new VerifyResult
        {
            SerialNumberId = serialNumberId,
            Success = false,
            ScannedBarcode = SimulateCorruptedBarcode(serial.GS1Barcode),
            ExpectedBarcode = serial.GS1Barcode,
            Message = "Barcode could not be read or is invalid (simulated)"
        };
    }

    /// <summary>
    /// Verifies the printed serial numbers of a work order in batch
    /// </summary>
    public async Task<VerifyBatchResult> VerifyBatchAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .Include(w => w.SerialNumbers)
            .FirstOrDefaultAsync(w => w.Id == workOrderId, cancellationToken);

        if (workOrder == null)
            throw new NotFoundException("Work order not found");

        // Take only serials in Printed status
        var serialsToVerify = workOrder.SerialNumbers
            .Where(s => s.Status == SerialNumberStatus.Printed)
            .OrderBy(s => s.Serial)
            .ToList();

        // One timestamp for the whole batch, so the serials inspected by one call form one EPCIS inspection event per outcome
        var batchTime = SerialNumber.NowUtcMs();

        var result = new VerifyBatchResult
        {
            Total = serialsToVerify.Count,
            Details = new List<VerifyResult>()
        };

        _logger.LogInformation("Batch verification started: {WorkOrderId}, {Count} items", workOrderId, serialsToVerify.Count);

        foreach (var serial in serialsToVerify)
        {
            var verifyResult = await VerifyAsync(serial.Id, batchTime, cancellationToken);
            result.Details.Add(verifyResult);

            if (verifyResult.Success)
                result.Verified++;
            else
                result.Rejected++;
        }

        _logger.LogInformation("Batch verification completed: {Verified} verified, {Rejected} rejected",
            result.Verified, result.Rejected);

        return result;
    }

    /// <summary>
    /// Re-verifies a rejected serial (manual check). Fails when the stored barcode is malformed.
    /// </summary>
    /// <exception cref="NotFoundException">The serial number does not exist</exception>
    public async Task<VerifyResult> RetryVerifyAsync(Guid serialNumberId, CancellationToken cancellationToken = default)
    {
        var serial = await _context.SerialNumbers
            .FirstOrDefaultAsync(s => s.Id == serialNumberId, cancellationToken);

        if (serial == null)
            throw new NotFoundException("Serial number not found");

        if (serial.Status != SerialNumberStatus.Rejected)
        {
            return new VerifyResult
            {
                SerialNumberId = serialNumberId,
                Success = false,
                ExpectedBarcode = serial.GS1Barcode,
                Message = $"Only rejected serials can be retried. Current status: {serial.Status}"
            };
        }

        // Manual check: overrides a camera read failure, but not a malformed stored barcode
        if (!ValidateGS1Format(serial.GS1Barcode))
        {
            _logger.LogWarning("Manual verification refused, stored barcode is malformed: {Serial}, Barcode: {Barcode}", serial.Serial, serial.GS1Barcode);

            return new VerifyResult
            {
                SerialNumberId = serialNumberId,
                Success = false,
                ScannedBarcode = serial.GS1Barcode,
                ExpectedBarcode = serial.GS1Barcode,
                Message = "GS1 format error"
            };
        }

        serial.Status = SerialNumberStatus.Verified;
        serial.InspectedAt = SerialNumber.NowUtcMs();
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Rejected serial manually verified: {Serial}", serial.Serial);

        return new VerifyResult
        {
            SerialNumberId = serialNumberId,
            Success = true,
            ScannedBarcode = serial.GS1Barcode,
            ExpectedBarcode = serial.GS1Barcode,
            Message = "Manual verification successful"
        };
    }

    /// <summary>
    /// Validates the GS1 barcode format
    /// </summary>
    private static bool ValidateGS1Format(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return false;

        // GS1 element string format: (01)GTIN(21)SERIAL(17)EXPIRY(10)LOT
        // Check the AI codes
        return barcode.Contains("(01)") && barcode.Contains("(21)");
    }

    /// <summary>
    /// Generates a corrupted barcode for the simulation
    /// </summary>
    private string SimulateCorruptedBarcode(string original)
    {
        if (string.IsNullOrEmpty(original) || original.Length < 5)
            return "???";

        var chars = original.ToCharArray();
        var pos = _random.Next(0, chars.Length);
        chars[pos] = '?';
        return new string(chars);
    }
}
