using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

/// <summary>
/// Serials and their stored barcodes are issued under the GTIN of the product at that time and stay reserved for it,
/// so the GTIN of a product is fixed once any work order (deleted ones included) has existed for it.
/// </summary>
public class ProductGtinImmutabilityTests
{
    private const string SeedGtin = "08690000000012";
    private const string OtherGtin = "4006381333931";
    private const string Message = "The GTIN of a product that has had work orders cannot be changed";

    private static UpdateProductDto Update(string gtin, string name = "P", Guid? customerId = null) =>
        new() { CustomerId = customerId ?? TestDb.SeedCustomerId, GTIN = gtin, Name = name };

    private static async Task<string> StoredGtinAsync(TestDb db) =>
        (await db.Context.Products.AsNoTracking().SingleAsync(p => p.Id == TestDb.SeedProduct1Id)).GTIN;

    [Fact]
    public async Task ChangeGtin_WithLiveWorkOrder_IsRejected_AndNothingIsWritten()
    {
        using var db = new TestDb();
        await db.CreateWorkOrderAsync(quantity: 5);

        var ex = await Assert.ThrowsAsync<ConflictException>(
            () => db.Products.UpdateAsync(TestDb.SeedProduct1Id, Update(OtherGtin, "Renamed")));

        Assert.Equal(Message, ex.Message);
        Assert.Equal(SeedGtin, await StoredGtinAsync(db));
        Assert.NotEqual("Renamed", (await db.Context.Products.AsNoTracking().SingleAsync(p => p.Id == TestDb.SeedProduct1Id)).Name);
    }

    [Fact]
    public async Task ChangeGtin_WhenOnlyWorkOrderWasSoftDeleted_IsStillRejected()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 5);
        await db.WorkOrders.DeleteAsync(wo.Id);
        await db.WorkOrders.DeleteAsync(Guid.Parse("44444444-4444-4444-4444-444444444444")); // seed work order

        await Assert.ThrowsAsync<ConflictException>(
            () => db.Products.UpdateAsync(TestDb.SeedProduct1Id, Update(OtherGtin)));

        Assert.Equal(SeedGtin, await StoredGtinAsync(db));
    }

    [Fact]
    public async Task ChangeGtin_WithoutAnyWorkOrder_IsAllowed()
    {
        using var db = new TestDb();
        var product = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = OtherGtin, Name = "P" });

        var updated = await db.Products.UpdateAsync(product.Id, Update("08690000000074"));

        Assert.Equal("08690000000074", updated!.GTIN);
    }

    [Fact]
    public async Task SameGtin_InUnpaddedForm_WithWorkOrders_IsNotAChange()
    {
        using var db = new TestDb();
        await db.CreateWorkOrderAsync(quantity: 5);

        var updated = await db.Products.UpdateAsync(TestDb.SeedProduct1Id, Update("8690000000012", "Renamed"));

        Assert.Equal(SeedGtin, updated!.GTIN);
        Assert.Equal("Renamed", updated.Name);
    }

    [Fact]
    public async Task OtherFields_StayEditable_WithWorkOrders()
    {
        using var db = new TestDb();
        await db.CreateWorkOrderAsync(quantity: 5);
        var customer = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C2", GLN = "4006381333931" });

        var updated = await db.Products.UpdateAsync(TestDb.SeedProduct1Id, Update(SeedGtin, "New name", customer.Id));

        Assert.Equal("New name", updated!.Name);
        Assert.Equal(customer.Id, updated.CustomerId);
    }

    [Fact]
    public async Task ChangeGtin_ToOneUsedByAnotherProduct_StillReportsTheDuplicate()
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<ConflictException>(
            () => db.Products.UpdateAsync(TestDb.SeedProduct1Id, Update("08690000000029")));

        Assert.Equal("A product with this GTIN already exists", ex.Message);
        Assert.Equal(SeedGtin, await StoredGtinAsync(db));
    }

    [Fact]
    public async Task ChangeGtin_AfterAnotherRequestCreatedAWorkOrder_IsRejected_EvenWithStaleContext()
    {
        using var db = new TestDb();
        var stale = await db.Context.Products.SingleAsync(p => p.Id == TestDb.SeedProduct1Id); // updater's context tracks it with no work orders
        Assert.Equal(SeedGtin, stale.GTIN);

        using var other = db.NewContext();
        await new WorkOrderService(other, db.GS1).CreateAsync(new CreateWorkOrderDto
        {
            ProductId = TestDb.SeedProduct1Id, Quantity = 3, LotNumber = "L", ExpiryDate = new DateOnly(2027, 6, 30),
            SerialStart = 1, BoxCapacity = 2, PalletCapacity = 2
        });

        await Assert.ThrowsAsync<ConflictException>(
            () => db.Products.UpdateAsync(TestDb.SeedProduct1Id, Update(OtherGtin)));

        Assert.Equal(SeedGtin, await StoredGtinAsync(db));
    }

    [Fact]
    public async Task WorkOrderCreate_AfterAnotherRequestChangedTheGtin_UsesTheNewGtin()
    {
        using var db = new TestDb();
        // A fresh product: the seeded one already has a work order
        var product = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = OtherGtin, Name = "P" });

        using var other = db.NewContext();
        await new ProductService(other, db.GS1).UpdateAsync(product.Id, Update("08690000000074"));

        // A request has its own context; db.Context already tracked the product from CreateAsync
        using var creator = db.NewContext();
        var wo = await new WorkOrderService(creator, db.GS1).CreateAsync(new CreateWorkOrderDto
        {
            ProductId = product.Id, Quantity = 2, LotNumber = "L", ExpiryDate = new DateOnly(2027, 6, 30),
            SerialStart = 1, BoxCapacity = 2, PalletCapacity = 2
        });

        Assert.Equal("08690000000074", wo.GTIN);
        var barcodes = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).Select(s => s.GS1Barcode).ToListAsync();
        Assert.All(barcodes, b => Assert.StartsWith("(01)08690000000074(21)", b));
    }
}
