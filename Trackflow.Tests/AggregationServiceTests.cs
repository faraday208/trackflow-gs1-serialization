using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

public class AggregationServiceTests
{
    [Fact]
    public async Task Aggregate_25Items_Box10_Pallet2_BuildsSerialBoxPalletHierarchy()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 25, serialStart: 1000, boxCapacity: 10, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);

        var result = await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.Equal(25, result.TotalSerials);
        Assert.Equal(3, result.TotalBoxes);    // 10 + 10 + 5
        Assert.Equal(2, result.TotalPallets);  // 2 boxes + 1 box

        var units = await db.Context.PackingUnits.Where(p => p.WorkOrderId == wo.Id).ToListAsync();
        var boxes = units.Where(u => u.Type == PackingUnitType.Box).ToList();
        var pallets = units.Where(u => u.Type == PackingUnitType.Pallet).ToList();

        var itemsPerBox = await db.Context.SerialNumbers
            .Where(s => s.WorkOrderId == wo.Id)
            .GroupBy(s => s.PackingUnitId)
            .Select(g => new { BoxId = g.Key, Count = g.Count() })
            .ToListAsync();
        Assert.Equal(new[] { 5, 10, 10 }, itemsPerBox.Select(x => x.Count).OrderBy(c => c));
        Assert.All(itemsPerBox, x => Assert.NotNull(x.BoxId));

        Assert.All(boxes, b => Assert.NotNull(b.ParentId));
        var boxesPerPallet = boxes.GroupBy(b => b.ParentId).Select(g => g.Count()).OrderBy(c => c).ToList();
        Assert.Equal(new[] { 1, 2 }, boxesPerPallet);
        Assert.All(pallets, p => Assert.Null(p.ParentId));

        Assert.All(await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).ToListAsync(),
            s => Assert.Equal(SerialNumberStatus.Aggregated, s.Status));
        Assert.Equal(WorkOrderStatus.Completed,
            (await db.Context.WorkOrders.SingleAsync(w => w.Id == wo.Id)).Status);

        AssertSsccsUniqueAndValid(units);
    }

    [Fact]
    public async Task Aggregate_OnlyIncludesVerifiedSerials()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 12, serialStart: 1);
        await db.VerifyAsync(wo.Id, count: 7);

        var result = await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.Equal(7, result.TotalSerials);
        Assert.Equal(5, await db.Context.SerialNumbers
            .CountAsync(s => s.WorkOrderId == wo.Id && s.Status == SerialNumberStatus.Generated));
    }

    [Fact]
    public async Task Aggregate_WithoutVerifiedSerials_Throws()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 3);

        await Assert.ThrowsAsync<ConflictException>(() => db.Aggregation.AggregateWorkOrderAsync(wo.Id));
    }

    [Fact]
    public async Task Aggregate_WithGlnShorterThan7Digits_ThrowsConflict()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 3);
        await db.VerifyAsync(wo.Id);
        // Bypass service validation: legacy / hand-edited data with a short GLN
        (await db.Context.Customers.SingleAsync()).GLN = "123";
        await db.Context.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Aggregation.AggregateWorkOrderAsync(wo.Id));
        Assert.Contains("GLN", ex.Message);
    }

    // ---- SSCC collision scenarios -------------------------------------------------------------

    [Fact]
    public async Task CreateBox_AfterAggregation_DoesNotReuseAnExistingSscc()
    {
        using var db = new TestDb();
        // 25 serials, only 20 verified: aggregation makes 2 boxes + 1 pallet (references 1, 2, 3)
        var wo = await db.CreateWorkOrderAsync(quantity: 25, serialStart: 1, boxCapacity: 10, palletCapacity: 2);
        await db.VerifyAsync(wo.Id, count: 20);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        // The remaining 5 serials get verified afterwards and are boxed manually.
        // Old logic used (boxCount + 1) = 3, which is the pallet's serial reference.
        await db.VerifyAsync(wo.Id);
        var ids = await db.Context.SerialNumbers
            .Where(s => s.WorkOrderId == wo.Id && s.Status == SerialNumberStatus.Verified)
            .Select(s => s.Id).ToListAsync();
        var box = await db.Aggregation.CreateBoxAsync(wo.Id, ids);

        Assert.True(SSCCGenerator.ValidateSSCC(box.SSCC));
        AssertSsccsUniqueAndValid(await db.Context.PackingUnits.ToListAsync());
    }

    [Fact]
    public async Task CreatePallet_AfterAggregation_DoesNotReuseAnExistingSscc()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 25, serialStart: 1, boxCapacity: 10, palletCapacity: 2);
        await db.VerifyAsync(wo.Id, count: 20);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        await db.VerifyAsync(wo.Id);
        var ids = await db.Context.SerialNumbers
            .Where(s => s.WorkOrderId == wo.Id && s.Status == SerialNumberStatus.Verified)
            .Select(s => s.Id).ToListAsync();
        var box = await db.Aggregation.CreateBoxAsync(wo.Id, ids);

        var pallet = await db.Aggregation.CreatePalletAsync(wo.Id, new List<Guid> { box.Id });

        Assert.True(SSCCGenerator.ValidateSSCC(pallet.SSCC));
        AssertSsccsUniqueAndValid(await db.Context.PackingUnits.ToListAsync());
    }

    [Fact]
    public async Task Aggregate_TwoWorkOrdersOfTheSameCompany_ProduceDistinctSsccs()
    {
        using var db = new TestDb();
        // Serial numbers are globally unique, so the second order uses another range
        var wo1 = await db.CreateWorkOrderAsync(quantity: 15, serialStart: 1, boxCapacity: 10, palletCapacity: 10);
        var wo2 = await db.CreateWorkOrderAsync(quantity: 15, serialStart: 5000, boxCapacity: 10, palletCapacity: 10,
            productId: TestDb.SeedProduct2Id);
        await db.VerifyAsync(wo1.Id);
        await db.VerifyAsync(wo2.Id);

        await db.Aggregation.AggregateWorkOrderAsync(wo1.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo2.Id); // old logic restarted at reference 1 -> unique index violation

        var units = await db.Context.PackingUnits.ToListAsync();
        Assert.Equal(6, units.Count);
        AssertSsccsUniqueAndValid(units);
    }

    [Fact]
    public async Task Aggregate_AfterReset_CanBeRepeated()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 15);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        await db.WorkOrders.ResetWorkOrderAsync(wo.Id);
        await db.VerifyAsync(wo.Id);

        var result = await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.Equal(2, result.TotalBoxes);
        AssertSsccsUniqueAndValid(await db.Context.PackingUnits.ToListAsync());
    }

    private static void AssertSsccsUniqueAndValid(IReadOnlyCollection<PackingUnit> units)
    {
        Assert.NotEmpty(units);
        Assert.All(units, u =>
        {
            Assert.Equal(18, u.SSCC.Length);
            Assert.True(SSCCGenerator.ValidateSSCC(u.SSCC), u.SSCC);
        });
        Assert.Equal(units.Count, units.Select(u => u.SSCC).Distinct().Count());
    }

    [Fact]
    public async Task Aggregate_RejectedCall_KeepsTheEarlierAggregation()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 25, serialStart: 1, boxCapacity: 10, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var ssccsBefore = (await db.Context.PackingUnits.Select(p => p.SSCC).ToListAsync()).OrderBy(x => x).ToList();

        // Nothing is Verified any more (all Aggregated), so this call must be rejected
        await Assert.ThrowsAsync<ConflictException>(() => db.Aggregation.AggregateWorkOrderAsync(wo.Id));

        var ssccsAfter = (await db.Context.PackingUnits.Select(p => p.SSCC).ToListAsync()).OrderBy(x => x).ToList();
        Assert.Equal(ssccsBefore, ssccsAfter);
        Assert.Equal(25, await db.Context.SerialNumbers
            .CountAsync(s => s.WorkOrderId == wo.Id && s.Status == SerialNumberStatus.Aggregated && s.PackingUnitId != null));
        Assert.Equal(WorkOrderStatus.Completed, (await db.Context.WorkOrders.SingleAsync(w => w.Id == wo.Id)).Status);
    }

    // ---- Empty and duplicate id lists --------------------------------------------------------

    [Fact]
    public async Task CreateBox_WithEmptyList_Throws_BeforeReservingAnSscc()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 2);
        await db.VerifyAsync(wo.Id);
        var countersBefore = await db.Context.SsccCounters.AsNoTracking().OrderBy(c => c.CompanyPrefix).ToListAsync();

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreateBoxAsync(wo.Id, new List<Guid>()));
        await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreateBoxAsync(wo.Id, null!));

        Assert.Contains("at least one", ex.Message);
        await AssertNothingReservedAsync(db, wo.Id, countersBefore);
    }

    [Fact]
    public async Task CreatePallet_WithEmptyList_Throws_BeforeReservingAnSscc()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 2);
        await db.VerifyAsync(wo.Id);
        var countersBefore = await db.Context.SsccCounters.AsNoTracking().OrderBy(c => c.CompanyPrefix).ToListAsync();

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreatePalletAsync(wo.Id, new List<Guid>()));
        await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreatePalletAsync(wo.Id, null!));

        Assert.Contains("at least one", ex.Message);
        await AssertNothingReservedAsync(db, wo.Id, countersBefore);
    }

    [Fact]
    public async Task CreateBoxAndPallet_WithDuplicateIds_AreRejected_AndChangeNothing()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 2);
        await db.VerifyAsync(wo.Id);
        var ids = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).Select(s => s.Id).ToListAsync();
        var box = await db.Aggregation.CreateBoxAsync(wo.Id, new List<Guid> { ids[0] });
        var countersBefore = await db.Context.SsccCounters.AsNoTracking().OrderBy(c => c.CompanyPrefix).ToListAsync();

        await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreateBoxAsync(wo.Id, new List<Guid> { ids[1], ids[1] }));
        await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreatePalletAsync(wo.Id, new List<Guid> { box.Id, box.Id }));

        Assert.Equal(SerialNumberStatus.Verified, (await db.Context.SerialNumbers.AsNoTracking().SingleAsync(s => s.Id == ids[1])).Status);
        Assert.Equal(1, await db.Context.PackingUnits.CountAsync(p => p.WorkOrderId == wo.Id));
        Assert.Equal(countersBefore.Select(c => c.NextReference), (await db.Context.SsccCounters.AsNoTracking().OrderBy(c => c.CompanyPrefix).ToListAsync()).Select(c => c.NextReference));
    }

    private static async Task AssertNothingReservedAsync(TestDb db, Guid workOrderId, List<SsccCounter> countersBefore)
    {
        var countersAfter = await db.Context.SsccCounters.AsNoTracking().OrderBy(c => c.CompanyPrefix).ToListAsync();
        Assert.Equal(countersBefore.Select(c => (c.CompanyPrefix, c.NextReference)), countersAfter.Select(c => (c.CompanyPrefix, c.NextReference)));
        Assert.Equal(0, await db.Context.PackingUnits.IgnoreQueryFilters().CountAsync(p => p.WorkOrderId == workOrderId));
    }
}
