using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Trackflow.Domain.Entities;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

public class EpcisExportServiceTests
{
    private const string Gtin = "08690000000012";   // seeded product 1
    private const string Gln = "8690000000005";     // seeded customer
    private static readonly DateTime T1 = new(2026, 12, 1, 8, 0, 0, 100, DateTimeKind.Utc);
    private static readonly DateTime T2 = new(2026, 12, 1, 8, 5, 0, 200, DateTimeKind.Utc);
    private static readonly DateTime T3 = new(2026, 12, 1, 8, 10, 0, 300, DateTimeKind.Utc);

    private static string Item(int serial) => $"https://id.gs1.org/01/{Gtin}/21/{serial:D10}";

    private static async Task<JsonElement> ExportAsync(TestDb db, Guid workOrderId)
    {
        db.Context.ChangeTracker.Clear(); // read like a new request would
        var document = await new Trackflow.Application.Services.EpcisExportService(db.Context).GetDocumentAsync(workOrderId);
        Assert.NotNull(document);
        return JsonSerializer.SerializeToElement(document, EpcisJson.Options);
    }

    private static List<JsonElement> Events(JsonElement document, string? bizStep = null) =>
        document.GetProperty("epcisBody").GetProperty("eventList").EnumerateArray()
            .Where(e => bizStep == null || e.GetProperty("bizStep").GetString() == bizStep).ToList();

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(x => x.GetString()!).ToArray();

    /// <summary>Sets the step timestamps and status of the serial with the given number (1-based, serial start 1).</summary>
    private static async Task SetAsync(TestDb db, Guid workOrderId, int number, SerialNumberStatus status, DateTime? printed, DateTime? inspected)
    {
        var serial = await db.Context.SerialNumbers.SingleAsync(s => s.WorkOrderId == workOrderId && s.Serial == number.ToString("D10"));
        serial.Status = status;
        serial.PrintedAt = printed;
        serial.InspectedAt = inspected;
        await db.Context.SaveChangesAsync();
    }

    [Fact]
    public async Task UnknownWorkOrder_ReturnsNull()
    {
        using var db = new TestDb();

        Assert.Null(await new Trackflow.Application.Services.EpcisExportService(db.Context).GetDocumentAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task DeletedWorkOrder_ReturnsNull()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(2);
        await db.WorkOrders.DeleteAsync(wo.Id);

        Assert.Null(await new Trackflow.Application.Services.EpcisExportService(db.Context).GetDocumentAsync(wo.Id));
    }

    [Fact]
    public async Task WorkOrderWithoutProgress_IsAValidEnvelopeWithAnEmptyEventList()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(3);

        var document = await ExportAsync(db, wo.Id);

        Assert.Equal(new[] { "@context", "type", "schemaVersion", "creationDate", "epcisBody" },
            document.EnumerateObject().Select(p => p.Name));
        Assert.Equal("https://ref.gs1.org/standards/epcis/2.0.0/epcis-context.jsonld", document.GetProperty("@context").GetString());
        Assert.Equal("EPCISDocument", document.GetProperty("type").GetString());
        Assert.Equal("2.0", document.GetProperty("schemaVersion").GetString());
        Assert.Empty(Events(document));
        Assert.Equal(JsonValueKind.Array, document.GetProperty("epcisBody").GetProperty("eventList").ValueKind);
        // With no event, creationDate is the work order's creation time (UTC, milliseconds)
        var created = (await db.Context.WorkOrders.AsNoTracking().SingleAsync(w => w.Id == wo.Id)).CreatedAt;
        Assert.Equal(created.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"), document.GetProperty("creationDate").GetString());
    }

    [Fact]
    public async Task Commissioning_OneObjectEventPerPrintTime_WithLotMasterData_AndLocation()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(5, lot: "LOT-X");
        foreach (var n in new[] { 1, 2, 3 }) await SetAsync(db, wo.Id, n, SerialNumberStatus.Printed, T1, null);
        foreach (var n in new[] { 4, 5 }) await SetAsync(db, wo.Id, n, SerialNumberStatus.Printed, T2, null);

        var events = Events(await ExportAsync(db, wo.Id));

        Assert.Equal(2, events.Count);
        var first = events[0];
        Assert.Equal(new[] { "type", "eventTime", "eventTimeZoneOffset", "action", "bizStep", "disposition", "readPoint", "bizLocation", "epcList", "ilmd" },
            first.EnumerateObject().Select(p => p.Name));
        Assert.Equal("ObjectEvent", first.GetProperty("type").GetString());
        Assert.Equal("2026-12-01T08:00:00.100Z", first.GetProperty("eventTime").GetString());
        Assert.Equal("+00:00", first.GetProperty("eventTimeZoneOffset").GetString());
        Assert.Equal("ADD", first.GetProperty("action").GetString());
        Assert.Equal("commissioning", first.GetProperty("bizStep").GetString());
        Assert.Equal("active", first.GetProperty("disposition").GetString());
        Assert.Equal($"https://id.gs1.org/414/{Gln}", first.GetProperty("readPoint").GetProperty("id").GetString());
        Assert.Equal($"https://id.gs1.org/414/{Gln}", first.GetProperty("bizLocation").GetProperty("id").GetString());
        Assert.Equal(new[] { Item(1), Item(2), Item(3) }, Strings(first.GetProperty("epcList")));
        Assert.Equal("LOT-X", first.GetProperty("ilmd").GetProperty("cbvmda:lotNumber").GetString());
        Assert.Equal("2027-06-30", first.GetProperty("ilmd").GetProperty("cbvmda:itemExpirationDate").GetString());
        Assert.Equal("2026-12-01T08:05:00.200Z", events[1].GetProperty("eventTime").GetString());
        Assert.Equal(new[] { Item(4), Item(5) }, Strings(events[1].GetProperty("epcList")));
    }

    [Fact]
    public async Task Inspection_SplitsByTimeAndOutcome_AndCountsAggregatedAsConformant()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(5);
        await SetAsync(db, wo.Id, 1, SerialNumberStatus.Verified, T1, T2);
        await SetAsync(db, wo.Id, 2, SerialNumberStatus.Aggregated, T1, T2);
        await SetAsync(db, wo.Id, 3, SerialNumberStatus.Rejected, T1, T2);
        await SetAsync(db, wo.Id, 4, SerialNumberStatus.Rejected, T1, T3);
        await SetAsync(db, wo.Id, 5, SerialNumberStatus.Verified, T1, T3);

        var events = Events(await ExportAsync(db, wo.Id), "inspecting");

        Assert.Equal(4, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal("ObjectEvent", e.GetProperty("type").GetString());
            Assert.Equal("OBSERVE", e.GetProperty("action").GetString());
            Assert.False(e.TryGetProperty("ilmd", out _), "ILMD is only allowed for action ADD");
        });
        // Same time: conformant before non_conformant (ordinal order of the disposition)
        Assert.Equal(("2026-12-01T08:05:00.200Z", "conformant"), (events[0].GetProperty("eventTime").GetString(), events[0].GetProperty("disposition").GetString()));
        Assert.Equal(new[] { Item(1), Item(2) }, Strings(events[0].GetProperty("epcList")));
        Assert.Equal(("2026-12-01T08:05:00.200Z", "non_conformant"), (events[1].GetProperty("eventTime").GetString(), events[1].GetProperty("disposition").GetString()));
        Assert.Equal(new[] { Item(3) }, Strings(events[1].GetProperty("epcList")));
        Assert.Equal(("2026-12-01T08:10:00.300Z", "conformant"), (events[2].GetProperty("eventTime").GetString(), events[2].GetProperty("disposition").GetString()));
        Assert.Equal(new[] { Item(5) }, Strings(events[2].GetProperty("epcList")));
        Assert.Equal(("2026-12-01T08:10:00.300Z", "non_conformant"), (events[3].GetProperty("eventTime").GetString(), events[3].GetProperty("disposition").GetString()));
        Assert.Equal(new[] { Item(4) }, Strings(events[3].GetProperty("epcList")));
    }

    [Fact]
    public async Task SerialsWithoutTheMatchingTimestamp_AreLeftOut()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(3);
        await SetAsync(db, wo.Id, 1, SerialNumberStatus.Verified, null, null); // e.g. a row the migration could not date
        await SetAsync(db, wo.Id, 2, SerialNumberStatus.Verified, T1, null);
        // serial 3 stays Generated

        var events = Events(await ExportAsync(db, wo.Id));

        var only = Assert.Single(events);
        Assert.Equal("commissioning", only.GetProperty("bizStep").GetString());
        Assert.Equal(new[] { Item(2) }, Strings(only.GetProperty("epcList")));
    }

    [Fact]
    public async Task Packing_BoxAndPalletAggregationEvents_WithSsccParents()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(5, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        db.Context.ChangeTracker.Clear();
        var units = await db.Context.PackingUnits.AsNoTracking().Where(u => u.WorkOrderId == wo.Id).ToListAsync();
        var boxes = units.Where(u => u.Type == PackingUnitType.Box).OrderBy(u => u.SSCC).ToList();
        var pallets = units.Where(u => u.Type == PackingUnitType.Pallet).OrderBy(u => u.SSCC).ToList();
        Assert.Equal(3, boxes.Count);
        Assert.Equal(2, pallets.Count);

        var events = Events(await ExportAsync(db, wo.Id), "packing");

        Assert.Equal(5, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal("AggregationEvent", e.GetProperty("type").GetString());
            Assert.Equal("ADD", e.GetProperty("action").GetString());
            Assert.False(e.TryGetProperty("disposition", out _), "CBV 2.0 recommends omitting disposition instead of in_progress");
            Assert.Equal(new[] { "type", "eventTime", "eventTimeZoneOffset", "action", "bizStep", "readPoint", "bizLocation", "parentID", "childEPCs" },
                e.EnumerateObject().Select(p => p.Name));
        });
        // Every SSCC appears exactly once as a parent, with the Digital Link form of AI (00)
        var parents = events.Select(e => e.GetProperty("parentID").GetString()!).ToList();
        Assert.Equal(units.Select(u => $"https://id.gs1.org/00/{u.SSCC}").OrderBy(x => x), parents.OrderBy(x => x));
        // Boxes carry serials: 2 + 2 + 1; the pallets carry box SSCCs
        var boxEvents = events.Where(e => e.GetProperty("childEPCs")[0].GetString()!.Contains("/01/")).ToList();
        var palletEvents = events.Except(boxEvents).ToList();
        Assert.Equal(3, boxEvents.Count);
        Assert.Equal(new[] { 1, 2, 2 }, boxEvents.Select(e => e.GetProperty("childEPCs").GetArrayLength()).OrderBy(x => x));
        Assert.Equal(Enumerable.Range(1, 5).Select(Item), boxEvents.SelectMany(e => Strings(e.GetProperty("childEPCs"))).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(2, palletEvents.Count);
        var palletChildren = palletEvents.SelectMany(e => Strings(e.GetProperty("childEPCs"))).OrderBy(x => x, StringComparer.Ordinal);
        Assert.Equal(boxes.Select(b => $"https://id.gs1.org/00/{b.SSCC}").OrderBy(x => x, StringComparer.Ordinal), palletChildren);
        // Each pallet's boxes were packed before the pallet: boxes come first in the list
        var firstPallet = events.FindIndex(e => palletEvents.Contains(e));
        Assert.All(boxEvents, b => Assert.True(events.IndexOf(b) < firstPallet || b.GetProperty("eventTime").GetString() == events[firstPallet].GetProperty("eventTime").GetString()));
    }

    [Fact]
    public async Task Packing_PalletNeverPrecedesItsBoxes_EvenWhenItsRowIsOlder()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(4, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var units = await db.Context.PackingUnits.Where(u => u.WorkOrderId == wo.Id).ToListAsync();
        units.Single(u => u.Type == PackingUnitType.Pallet).CreatedAt = T1; // older than both boxes
        foreach (var box in units.Where(u => u.Type == PackingUnitType.Box)) box.CreatedAt = T2;
        await db.Context.SaveChangesAsync();

        var events = Events(await ExportAsync(db, wo.Id), "packing");

        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal("2026-12-01T08:05:00.200Z", e.GetProperty("eventTime").GetString()));
        Assert.StartsWith("https://id.gs1.org/01/", events[0].GetProperty("childEPCs")[0].GetString()!.Substring(0, 22));
        Assert.StartsWith("https://id.gs1.org/01/", events[1].GetProperty("childEPCs")[0].GetString()!.Substring(0, 22));
        Assert.StartsWith("https://id.gs1.org/00/", events[2].GetProperty("childEPCs")[0].GetString()!.Substring(0, 22)); // the pallet last
    }

    [Fact]
    public async Task Packing_ManualBoxAndPallet_AreExported_AndEmptyUnitsAreSkipped()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(3);
        await db.VerifyAsync(wo.Id);
        var ids = (await db.SerialsAsync(wo.Id)).Select(s => s.Id).ToList();
        var box = await db.Aggregation.CreateBoxAsync(wo.Id, ids.Take(2).ToList());
        await db.Aggregation.CreatePalletAsync(wo.Id, new List<Guid> { box.Id });
        // A box without serials and a pallet without boxes cannot be built through the API; rows like that are not exported
        db.Context.PackingUnits.Add(new PackingUnit { Id = Guid.NewGuid(), WorkOrderId = wo.Id, Type = PackingUnitType.Box, SSCC = "086900000099999991" });
        db.Context.PackingUnits.Add(new PackingUnit { Id = Guid.NewGuid(), WorkOrderId = wo.Id, Type = PackingUnitType.Pallet, SSCC = "086900000099999992" });
        await db.Context.SaveChangesAsync();

        var events = Events(await ExportAsync(db, wo.Id), "packing");

        Assert.Equal(2, events.Count);
        Assert.Equal($"https://id.gs1.org/00/{box.SSCC}", events[1].GetProperty("childEPCs")[0].GetString());
    }

    [Fact]
    public async Task Reset_RemovesEveryEvent()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(4, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        Assert.NotEmpty(Events(await ExportAsync(db, wo.Id)));

        await db.WorkOrders.ResetWorkOrderAsync(wo.Id);

        Assert.Empty(Events(await ExportAsync(db, wo.Id)));
    }

    [Fact]
    public async Task SoftDeletedSerialsAndPackingUnits_AreNotExported()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(4, boxCapacity: 2, palletCapacity: 1);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var serial = await db.Context.SerialNumbers.SingleAsync(s => s.WorkOrderId == wo.Id && s.Serial == "0000000001");
        serial.MarkDeleted();
        var deletedBox = await db.Context.PackingUnits.FirstAsync(u => u.WorkOrderId == wo.Id && u.Type == PackingUnitType.Box && u.Id != serial.PackingUnitId);
        deletedBox.MarkDeleted();
        await db.Context.SaveChangesAsync();

        var document = await ExportAsync(db, wo.Id);
        var text = document.GetRawText();

        Assert.DoesNotContain(Item(1), text);
        Assert.DoesNotContain(deletedBox.SSCC, text);
        Assert.Equal(3, Events(document).SelectMany(e => e.TryGetProperty("epcList", out var l) ? Strings(l) : Array.Empty<string>()).Distinct().Count());
    }

    [Fact]
    public async Task Output_IsIdenticalForUnchangedData_AndEventsAreOrderedByTime()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(4, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        var first = (await ExportAsync(db, wo.Id)).GetRawText();
        var second = (await ExportAsync(db, wo.Id)).GetRawText();

        Assert.Equal(first, second);
        var times = Events(JsonDocument.Parse(first).RootElement).Select(e => e.GetProperty("eventTime").GetString()!).ToList();
        Assert.Equal(times.OrderBy(t => t, StringComparer.Ordinal), times);
        var creation = JsonDocument.Parse(first).RootElement.GetProperty("creationDate").GetString();
        Assert.Equal(times.Last(), creation);
    }

    [Fact]
    public async Task SerialsWithTheirOwnGtin_UseTheProductOfTheWorkOrder()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1, productId: TestDb.SeedProduct2Id);
        await SetAsync(db, wo.Id, 1, SerialNumberStatus.Printed, T1, null);

        var events = Events(await ExportAsync(db, wo.Id));

        Assert.Equal("https://id.gs1.org/01/08690000000029/21/0000000001", Strings(events.Single().GetProperty("epcList")).Single());
    }
}
