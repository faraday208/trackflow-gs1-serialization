using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

public class WorkOrderServiceTests
{
    [Fact]
    public async Task Create_GeneratesQuantitySerialsStartingAtSerialStart_WithElementStrings()
    {
        using var db = new TestDb();

        var dto = await db.CreateWorkOrderAsync(quantity: 5, serialStart: 100, lot: "LOT-A");

        var serials = await db.Context.SerialNumbers
            .Where(s => s.WorkOrderId == dto.Id)
            .OrderBy(s => s.Serial)
            .ToListAsync();

        Assert.Equal(5, serials.Count);
        Assert.Equal(new[] { "0000000100", "0000000101", "0000000102", "0000000103", "0000000104" },
            serials.Select(s => s.Serial));
        Assert.All(serials, s => Assert.Equal(SerialNumberStatus.Generated, s.Status));
        Assert.Equal("(01)08690000000012(21)0000000100(17)270630(10)LOT-A", serials[0].GS1Barcode);
        Assert.Equal("(01)08690000000012(21)0000000104(17)270630(10)LOT-A", serials[4].GS1Barcode);
        Assert.Equal(WorkOrderStatus.Created, dto.Status);
    }

    [Fact]
    public async Task Create_AllowsSerialStartZero()
    {
        using var db = new TestDb();

        var dto = await db.CreateWorkOrderAsync(quantity: 2, serialStart: 0);

        var first = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == dto.Id).OrderBy(s => s.Serial).FirstAsync();
        Assert.Equal("0000000000", first.Serial);
    }

    [Fact]
    public async Task Create_AllowsLotNumberOfExactly20Characters()
    {
        using var db = new TestDb();

        var dto = await db.CreateWorkOrderAsync(quantity: 1, lot: new string('A', 20));

        Assert.Equal(20, dto.LotNumber.Length);
    }

    [Theory]
    [InlineData(0, 10, 10, 1, "LOT", "Quantity")]
    [InlineData(-5, 10, 10, 1, "LOT", "Quantity")]
    [InlineData(10_001, 10, 10, 1, "LOT", "Quantity")]
    [InlineData(5, 10, 10, int.MaxValue - 3, "LOT", "serial number range")]
    [InlineData(5, 0, 10, 1, "LOT", "Box capacity")]
    [InlineData(5, 10, 0, 1, "LOT", "Pallet capacity")]
    [InlineData(5, 10, 10, -1, "LOT", "Serial start")]
    [InlineData(5, 10, 10, 1, "", "Lot number")]
    [InlineData(5, 10, 10, 1, "   ", "Lot number")]
    [InlineData(5, 10, 10, 1, "123456789012345678901", "Lot number")] // 21 chars
    public async Task Create_RejectsInvalidInput(int quantity, int box, int pallet, int serialStart, string lot, string messagePart)
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() =>
            db.CreateWorkOrderAsync(quantity, serialStart, box, pallet, lot));

        Assert.Contains(messagePart, ex.Message);
        Assert.Empty(db.Context.SerialNumbers.Where(s => s.Serial.Length > 0));
    }

    [Fact]
    public async Task Create_RejectsUnknownProduct()
    {
        using var db = new TestDb();

        await Assert.ThrowsAsync<InvalidRequestException>(() =>
            db.CreateWorkOrderAsync(quantity: 1, productId: Guid.NewGuid()));
    }

    // ---- Serial uniqueness is per GTIN (product), not global ----------------------------------

    [Fact]
    public async Task Create_SameProductOverlappingRange_IsRejectedWithTakenRangeInMessage()
    {
        using var db = new TestDb();
        await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.CreateWorkOrderAsync(quantity: 10, serialStart: 6));

        Assert.Contains("0000000006-0000000015", ex.Message);   // requested
        Assert.Contains("0000000006-0000000010", ex.Message);   // taken
    }

    [Fact]
    public async Task Create_SameProductNonOverlappingRange_IsAccepted()
    {
        using var db = new TestDb();
        await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1);

        await db.CreateWorkOrderAsync(quantity: 10, serialStart: 11);

        Assert.Equal(20, await db.Context.SerialNumbers.CountAsync());
    }

    [Fact]
    public async Task Create_DifferentProductsMayBothStartAt1()
    {
        using var db = new TestDb();

        await db.CreateWorkOrderAsync(quantity: 5, serialStart: 1, productId: TestDb.SeedProduct1Id);
        await db.CreateWorkOrderAsync(quantity: 5, serialStart: 1, productId: TestDb.SeedProduct2Id);

        Assert.Equal(10, await db.Context.SerialNumbers.CountAsync());
        Assert.Equal(2, await db.Context.SerialNumbers.Where(s => s.Serial == "0000000001").CountAsync());
    }

    [Fact]
    public async Task GetDetail_ReportsItemCountPerPackingUnit()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 25, serialStart: 1, boxCapacity: 10, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        var detail = await db.WorkOrders.GetDetailAsync(wo.Id);

        var pallets = detail!.PackingUnits;
        Assert.Equal(new[] { 1, 2 }, pallets.Select(p => p.ItemCount).OrderBy(c => c));
        var boxes = pallets.SelectMany(p => p.Children).ToList();
        Assert.Equal(new[] { 5, 10, 10 }, boxes.Select(b => b.ItemCount).OrderBy(c => c));
    }

    [Theory]
    [InlineData(99)]
    [InlineData(-1)]
    [InlineData(4)]
    public async Task UpdateStatus_UndefinedValue_Throws_AndStoresNothing(int value)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 1);

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.WorkOrders.UpdateStatusAsync(wo.Id, (WorkOrderStatus)value));

        Assert.Contains("Invalid work order status", ex.Message);
        db.Context.ChangeTracker.Clear();
        Assert.Equal(WorkOrderStatus.Created, (await db.Context.WorkOrders.SingleAsync(w => w.Id == wo.Id)).Status);
    }
}
