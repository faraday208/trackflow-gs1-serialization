using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Trackflow.Application.Services;
using Trackflow.Domain.Entities;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>Services of the production line simulation on a TestDb, and helpers to put serials into a given status.</summary>
internal static class LineTestHelpers
{
    public static PrinterService Printer(this TestDb db) => new(db.Context, NullLogger<PrinterService>.Instance);
    public static CameraService Camera(this TestDb db) => new(db.Context, NullLogger<CameraService>.Instance);
    public static PLCService Plc(this TestDb db) => new(db.Context, NullLogger<PLCService>.Instance);

    /// <summary>Serials of a work order ordered by serial number.</summary>
    public static Task<List<SerialNumber>> SerialsAsync(this TestDb db, Guid workOrderId) =>
        db.Context.SerialNumbers.AsNoTracking().Where(s => s.WorkOrderId == workOrderId).OrderBy(s => s.Serial).ToListAsync();

    /// <summary>Forces one serial into a status (the workflow normally does this through printer and camera).</summary>
    public static async Task<SerialNumber> SetStatusAsync(this TestDb db, Guid workOrderId, int index, SerialNumberStatus status)
    {
        var serial = (await db.Context.SerialNumbers.Where(s => s.WorkOrderId == workOrderId).OrderBy(s => s.Serial).ToListAsync())[index];
        serial.Status = status;
        await db.Context.SaveChangesAsync();
        return serial;
    }

    /// <summary>Reads the current status of a serial from the database, bypassing the change tracker.</summary>
    public static Task<SerialNumberStatus> StatusOfAsync(this TestDb db, Guid serialId) =>
        db.Context.SerialNumbers.AsNoTracking().Where(s => s.Id == serialId).Select(s => s.Status).SingleAsync();

    /// <summary>Counts of serials per status for a work order.</summary>
    public static async Task<Dictionary<SerialNumberStatus, int>> StatusCountsAsync(this TestDb db, Guid workOrderId) =>
        (await db.SerialsAsync(workOrderId)).GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
}
