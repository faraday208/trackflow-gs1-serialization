using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Domain.Entities;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// SSCC serial references come from one counter per company prefix, advanced by an atomic block reservation. SQLite
/// serializes writers, so these tests pin the bookkeeping (blocks, independence of prefixes, seeding, exhaustion);
/// the interleaving itself is proven on SQL Server by scripts/race-check.sh (scenario "sscc").
/// </summary>
public class SsccAllocationTests
{
    private const string SeedPrefix = "8690000";

    /// <summary>Quantity 4, box 2, pallet 2: one aggregation issues 2 boxes + 1 pallet = 3 references.</summary>
    private static async Task<Guid> VerifiedWorkOrderAsync(TestDb db, Guid? productId = null, int serialStart = 1)
    {
        var wo = await db.CreateWorkOrderAsync(quantity: 4, serialStart: serialStart, boxCapacity: 2, palletCapacity: 2, productId: productId);
        await db.VerifyAsync(wo.Id);
        return wo.Id;
    }

    /// <summary>Puts every serial of the work order back to Verified, so it can be aggregated again.</summary>
    private static async Task ReverifyAsync(TestDb db, Guid workOrderId)
    {
        await db.Context.SerialNumbers.Where(s => s.WorkOrderId == workOrderId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SerialNumberStatus.Verified).SetProperty(x => x.PackingUnitId, (Guid?)null));
        db.Context.ChangeTracker.Clear(); // the tracked copies still show the old status
    }

    private static int Reference(string sscc) => int.Parse(sscc.Substring(8, 9));

    private static async Task<List<int>> ReferencesAsync(TestDb db, string prefix) =>
        (await db.Context.PackingUnits.IgnoreQueryFilters()
            .Where(p => p.SSCC.StartsWith("0" + prefix)).Select(p => p.SSCC).ToListAsync())
        .Select(Reference).OrderBy(r => r).ToList();

    private static Task<SsccCounter> CounterAsync(TestDb db, string prefix) =>
        db.Context.SsccCounters.AsNoTracking().SingleAsync(c => c.CompanyPrefix == prefix);

    [Fact]
    public async Task TwoWorkOrdersOfOneCompany_InterleavedThroughTwoContexts_GetDisjointContiguousBlocks()
    {
        using var db = new TestDb();
        var wo1 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct1Id);
        var wo2 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct2Id);
        using var other = db.NewContext();
        var otherAggregation = new AggregationService(other);

        await db.Aggregation.AggregateWorkOrderAsync(wo1);
        var afterFirst = await ReferencesAsync(db, SeedPrefix);
        await otherAggregation.AggregateWorkOrderAsync(wo2);
        var afterSecond = await ReferencesAsync(db, SeedPrefix);
        await ReverifyAsync(db, wo1);
        await db.Aggregation.AggregateWorkOrderAsync(wo1); // re-aggregation issues a fresh block

        Assert.Equal(new[] { 1, 2, 3 }, afterFirst);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, afterSecond);
        var all = await ReferencesAsync(db, SeedPrefix);
        Assert.Equal(Enumerable.Range(1, 9), all);
        Assert.Equal(10, (await CounterAsync(db, SeedPrefix)).NextReference);
    }

    [Fact]
    public async Task BoxAndPalletCreation_ReserveOneReferenceEach_FromTheSameCounter()
    {
        using var db = new TestDb();
        var wo = await VerifiedWorkOrderAsync(db);
        await db.Aggregation.AggregateWorkOrderAsync(wo);
        await db.VerifyAsync(wo);
        var loose = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo && s.Status == SerialNumberStatus.Verified).ToListAsync();
        Assert.Empty(loose); // all four are aggregated, so box creation needs a second work order's serials

        var wo2 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct2Id);
        var ids = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo2).Select(s => s.Id).Take(2).ToListAsync();
        var box = await db.Aggregation.CreateBoxAsync(wo2, ids);
        var pallet = await db.Aggregation.CreatePalletAsync(wo2, new List<Guid> { box.Id });

        Assert.Equal(4, Reference(box.SSCC));
        Assert.Equal(5, Reference(pallet.SSCC));
        Assert.Equal(6, (await CounterAsync(db, SeedPrefix)).NextReference);
    }

    [Fact]
    public async Task DifferentPrefixes_HaveIndependentCounters()
    {
        using var db = new TestDb();
        var customer = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "Other", GLN = "5901234123457" });
        var product = await db.Products.CreateAsync(new CreateProductDto { CustomerId = customer.Id, GTIN = "4006381333931", Name = "P" });
        var wo1 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct1Id);
        var wo2 = await VerifiedWorkOrderAsync(db, product.Id);

        await db.Aggregation.AggregateWorkOrderAsync(wo1);
        await db.Aggregation.AggregateWorkOrderAsync(wo2);
        await ReverifyAsync(db, wo1);
        await db.Aggregation.AggregateWorkOrderAsync(wo1);

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, await ReferencesAsync(db, SeedPrefix));
        Assert.Equal(new[] { 1, 2, 3 }, await ReferencesAsync(db, "5901234"));
        Assert.Equal(7, (await CounterAsync(db, SeedPrefix)).NextReference);
        Assert.Equal(4, (await CounterAsync(db, "5901234")).NextReference);
    }

    [Fact]
    public async Task References_AreNeverReissued_AfterSoftDeleteAndResetAndReaggregation()
    {
        using var db = new TestDb();
        var wo1 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct1Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo1);
        Assert.True(await db.WorkOrders.DeleteAsync(wo1)); // soft deletes its packing units, references 1-3 stay issued

        var wo2 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct2Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo2);
        await ReverifyAsync(db, wo2);
        await db.Aggregation.AggregateWorkOrderAsync(wo2);

        Assert.Equal(Enumerable.Range(1, 9), await ReferencesAsync(db, SeedPrefix));
        var live = await db.Context.PackingUnits.Select(p => Reference(p.SSCC)).ToListAsync();
        Assert.All(live, r => Assert.True(r >= 4));
    }

    [Fact]
    public async Task FirstUseOfAPrefix_StartsAboveTheHighestStoredSscc_DeletedOnesIncluded()
    {
        using var db = new TestDb();
        var wo1 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct1Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo1);
        // An upgraded database without counter rows: same state the counter table has before the first allocation
        db.Context.SsccCounters.RemoveRange(db.Context.SsccCounters);
        await db.Context.SaveChangesAsync();
        await db.Context.PackingUnits.Where(p => p.WorkOrderId == wo1 && p.Type == PackingUnitType.Pallet)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeleted, true)); // the highest reference is soft deleted

        var wo2 = await VerifiedWorkOrderAsync(db, TestDb.SeedProduct2Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo2);

        Assert.Equal(Enumerable.Range(1, 6), await ReferencesAsync(db, SeedPrefix));
    }

    [Fact]
    public async Task ExhaustedReferenceSpace_IsRejectedWithAClearError_AndChangesNothing()
    {
        using var db = new TestDb();
        var wo = await VerifiedWorkOrderAsync(db);
        db.Context.SsccCounters.Add(new SsccCounter { CompanyPrefix = SeedPrefix, NextReference = SSCCGenerator.MaxSerialReference - 1 }); // 2 left, 3 needed
        await db.Context.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Aggregation.AggregateWorkOrderAsync(wo));

        Assert.Contains("exhausted", ex.Message);
        Assert.Contains("3 needed, 2 left", ex.Message);
        Assert.Equal(SSCCGenerator.MaxSerialReference - 1, (await CounterAsync(db, SeedPrefix)).NextReference);
        Assert.Empty(await db.Context.PackingUnits.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(4, await db.Context.SerialNumbers.CountAsync(s => s.WorkOrderId == wo && s.Status == SerialNumberStatus.Verified));
    }

    [Fact]
    public async Task LastReference_CanBeIssued_ButNotOneMore()
    {
        using var db = new TestDb();
        var wo = await VerifiedWorkOrderAsync(db);
        db.Context.SsccCounters.Add(new SsccCounter { CompanyPrefix = SeedPrefix, NextReference = SSCCGenerator.MaxSerialReference });
        await db.Context.SaveChangesAsync();
        var ids = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo).Select(s => s.Id).Take(2).ToListAsync();

        var box = await db.Aggregation.CreateBoxAsync(wo, ids);

        Assert.Equal(18, box.SSCC.Length);
        Assert.True(SSCCGenerator.ValidateSSCC(box.SSCC));
        Assert.Equal(SSCCGenerator.MaxSerialReference, Reference(box.SSCC));
        var rest = await db.Context.SerialNumbers
            .Where(s => s.WorkOrderId == wo && s.Status == SerialNumberStatus.Verified).Select(s => s.Id).ToListAsync();
        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Aggregation.CreateBoxAsync(wo, rest));
        Assert.Contains("exhausted", ex.Message);
    }
}
