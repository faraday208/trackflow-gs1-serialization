using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

/// <summary>
/// Derives an EPCIS 2.0 document for one work order from the recorded state of its serials and packing units.
/// There is no event store: events are rebuilt on every request, so the output is deterministic for unchanged data
/// and follows later changes (for example a reset removes the events).
/// <list type="bullet">
/// <item>Commissioning (ObjectEvent ADD): serials with a print time, one event per distinct print time.</item>
/// <item>Inspection (ObjectEvent OBSERVE): serials with an inspection time, one event per distinct time and outcome.</item>
/// <item>Packing (AggregationEvent ADD): one event per box (parent SSCC, child serials) and per pallet (parent SSCC,
/// child box SSCCs), timed at the packing unit's creation.</item>
/// </list>
/// A serial in a status that implies a step but without the matching timestamp (rows from before the timestamps existed
/// that the migration could not backfill) is left out: event times are never invented.
/// </summary>
public class EpcisExportService
{
    private const string BizStepCommissioning = "commissioning";
    private const string BizStepInspecting = "inspecting";
    private const string BizStepPacking = "packing";
    private const string DispositionActive = "active";
    private const string DispositionConformant = "conformant";
    private const string DispositionNonConformant = "non_conformant";

    private readonly AppDbContext _context;

    public EpcisExportService(AppDbContext context)
    {
        _context = context;
    }

    /// <returns>The document, or null when the work order does not exist or is deleted.</returns>
    public async Task<EpcisDocument?> GetDocumentAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .AsNoTracking()
            .Include(w => w.Product)
                .ThenInclude(p => p.Customer)
            .FirstOrDefaultAsync(w => w.Id == workOrderId, cancellationToken);

        if (workOrder == null)
            return null;

        var serials = await _context.SerialNumbers.AsNoTracking().Where(s => s.WorkOrderId == workOrderId).ToListAsync(cancellationToken);
        var units = await _context.PackingUnits.AsNoTracking().Where(p => p.WorkOrderId == workOrderId).ToListAsync(cancellationToken);

        var gtin = workOrder.Product.GTIN;
        var location = GS1DigitalLink.Sgln(workOrder.Product.Customer.GLN);
        var ordered = new List<(DateTime Time, int Rank, string Key, EpcisEvent Event)>();

        EpcisEvent Place(EpcisEvent e, DateTime time)
        {
            e.EventTime = FormatTime(time);
            e.ReadPoint = new EpcisLocation { Id = location };
            e.BizLocation = new EpcisLocation { Id = location };
            return e;
        }

        // 1. Commissioning: one event per print batch
        foreach (var group in serials.Where(s => s.PrintedAt != null).GroupBy(s => TruncateToMs(s.PrintedAt!.Value)))
        {
            var e = new EpcisObjectEvent
            {
                Action = "ADD",
                BizStep = BizStepCommissioning,
                Disposition = DispositionActive,
                EpcList = Epcs(group, gtin),
                Ilmd = new Dictionary<string, string>
                {
                    ["cbvmda:lotNumber"] = workOrder.LotNumber,
                    ["cbvmda:itemExpirationDate"] = workOrder.ExpiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                }
            };
            ordered.Add((group.Key, 0, string.Empty, Place(e, group.Key)));
        }

        // 2. Inspection: one event per inspection batch and outcome. Rejected is the only failing status;
        // Verified and Aggregated serials both passed (aggregation happens after a successful inspection).
        foreach (var group in serials.Where(s => s.InspectedAt != null)
                     .GroupBy(s => (Time: TruncateToMs(s.InspectedAt!.Value), Passed: s.Status != SerialNumberStatus.Rejected)))
        {
            var disposition = group.Key.Passed ? DispositionConformant : DispositionNonConformant;
            var e = new EpcisObjectEvent
            {
                Action = "OBSERVE",
                BizStep = BizStepInspecting,
                Disposition = disposition,
                EpcList = Epcs(group, gtin)
            };
            ordered.Add((group.Key.Time, 1, disposition, Place(e, group.Key.Time)));
        }

        // 3. Packing: boxes first, then pallets. A pallet cannot be packed before its boxes exist, so its time is never
        // earlier than that of any of its boxes (they are inserted by the same save, a few ticks apart).
        var serialsByUnit = serials.Where(s => s.PackingUnitId != null).ToLookup(s => s.PackingUnitId!.Value);
        var boxTimes = new Dictionary<Guid, DateTime>();
        foreach (var box in units.Where(u => u.Type == PackingUnitType.Box))
        {
            var children = serialsByUnit[box.Id].ToList();
            var time = TruncateToMs(box.CreatedAt);
            boxTimes[box.Id] = time;
            if (children.Count == 0)
                continue;

            var e = new EpcisAggregationEvent
            {
                Action = "ADD",
                BizStep = BizStepPacking,
                ParentId = GS1DigitalLink.Sscc(box.SSCC),
                ChildEpcs = Epcs(children, gtin)
            };
            ordered.Add((time, 2, e.ParentId, Place(e, time)));
        }

        foreach (var pallet in units.Where(u => u.Type == PackingUnitType.Pallet))
        {
            var boxes = units.Where(u => u.ParentId == pallet.Id && u.Type == PackingUnitType.Box).ToList();
            if (boxes.Count == 0)
                continue;

            var time = boxes.Select(b => boxTimes[b.Id]).Append(TruncateToMs(pallet.CreatedAt)).Max();
            var e = new EpcisAggregationEvent
            {
                Action = "ADD",
                BizStep = BizStepPacking,
                ParentId = GS1DigitalLink.Sscc(pallet.SSCC),
                ChildEpcs = boxes.Select(b => GS1DigitalLink.Sscc(b.SSCC)).OrderBy(x => x, StringComparer.Ordinal).ToList()
            };
            ordered.Add((time, 3, e.ParentId, Place(e, time)));
        }

        var events = ordered
            .OrderBy(x => x.Time).ThenBy(x => x.Rank).ThenBy(x => x.Key, StringComparer.Ordinal)
            .ToList();

        return new EpcisDocument
        {
            // creationDate is required by the schema. The request time would make the output differ on every call,
            // so it is the time of the newest recorded event (the work order's creation when there is none).
            CreationDate = FormatTime(events.Count == 0 ? TruncateToMs(workOrder.CreatedAt) : events.Max(x => x.Time)),
            EpcisBody = new EpcisBody { EventList = events.Select(x => x.Event).ToList() }
        };
    }

    private static List<string> Epcs(IEnumerable<SerialNumber> serials, string gtin) =>
        serials.OrderBy(s => s.Serial, StringComparer.Ordinal).Select(s => GS1DigitalLink.Sgtin(gtin, s.Serial)).ToList();

    /// <summary>Database values come back with Kind Unspecified; every stored timestamp is UTC.</summary>
    private static DateTime TruncateToMs(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

    private static string FormatTime(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
