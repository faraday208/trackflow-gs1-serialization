using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Domain.Entities;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

public class SoftDeleteTests
{
    private const string NewGln = "4006381333931";
    private const string NewGtin = "4006381333931";

    [Fact]
    public async Task DeleteCustomer_MarksRow_HidesIt_AndAllowsSameGln()
    {
        using var db = new TestDb();
        var customer = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C", GLN = NewGln });

        Assert.True(await db.Customers.DeleteAsync(customer.Id));

        var row = await db.Context.Customers.IgnoreQueryFilters().SingleAsync(c => c.Id == customer.Id);
        Assert.True(row.IsDeleted);
        Assert.NotNull(row.DeletedAt);
        Assert.Null(await db.Customers.GetByIdAsync(customer.Id));
        Assert.DoesNotContain(await db.Customers.GetAllAsync(), c => c.Id == customer.Id);
        Assert.False(await db.Customers.DeleteAsync(customer.Id)); // 404 behaviour unchanged

        var again = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C2", GLN = NewGln });
        Assert.NotEqual(customer.Id, again.Id);
        Assert.Equal(2, await db.Context.Customers.IgnoreQueryFilters().CountAsync(c => c.GLN == NewGln));
    }

    [Fact]
    public async Task DeleteCustomer_WithProducts_IsRejected_AndNothingIsMarked()
    {
        using var db = new TestDb();

        await Assert.ThrowsAsync<ConflictException>(() => db.Customers.DeleteAsync(TestDb.SeedCustomerId));

        Assert.NotNull(await db.Customers.GetByIdAsync(TestDb.SeedCustomerId));
    }

    [Fact]
    public async Task DeleteCustomer_AfterItsProductsWereDeleted_Succeeds()
    {
        using var db = new TestDb();
        var customer = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C", GLN = NewGln });
        var product = await db.Products.CreateAsync(new CreateProductDto { CustomerId = customer.Id, GTIN = NewGtin, Name = "P" });
        await db.Products.DeleteAsync(product.Id);

        Assert.True(await db.Customers.DeleteAsync(customer.Id));
    }

    [Fact]
    public async Task DeleteProduct_MarksRow_HidesIt_AndAllowsSameGtin()
    {
        using var db = new TestDb();
        var product = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = NewGtin, Name = "P" });

        Assert.True(await db.Products.DeleteAsync(product.Id));

        var row = await db.Context.Products.IgnoreQueryFilters().SingleAsync(p => p.Id == product.Id);
        Assert.True(row.IsDeleted);
        Assert.NotNull(row.DeletedAt);
        Assert.Null(await db.Products.GetByIdAsync(product.Id));
        Assert.DoesNotContain(await db.Products.GetAllAsync(), p => p.Id == product.Id);
        Assert.False(await db.Products.DeleteAsync(product.Id));

        var again = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = NewGtin, Name = "P2" });
        Assert.NotEqual(product.Id, again.Id);
    }

    [Fact]
    public async Task DeleteProduct_WithWorkOrders_IsRejected_ButAllowedOnceTheyAreDeleted()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 5);

        await Assert.ThrowsAsync<ConflictException>(() => db.Products.DeleteAsync(TestDb.SeedProduct1Id));
        await db.WorkOrders.DeleteAsync(wo.Id);
        await db.WorkOrders.DeleteAsync(Guid.Parse("44444444-4444-4444-4444-444444444444")); // seed work order

        Assert.True(await db.Products.DeleteAsync(TestDb.SeedProduct1Id));
    }

    [Fact]
    public async Task DeleteWorkOrder_MarksOrderSerialsAndPackingUnits_AndHidesThem()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 15);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.True(await db.WorkOrders.DeleteAsync(wo.Id));

        var order = await db.Context.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.Id == wo.Id);
        Assert.True(order.IsDeleted);
        Assert.NotNull(order.DeletedAt);
        var serials = await db.Context.SerialNumbers.IgnoreQueryFilters().Where(s => s.WorkOrderId == wo.Id).ToListAsync();
        var units = await db.Context.PackingUnits.IgnoreQueryFilters().Where(p => p.WorkOrderId == wo.Id).ToListAsync();
        Assert.Equal(15, serials.Count);
        Assert.Equal(3, units.Count);
        Assert.All(serials, s => { Assert.True(s.IsDeleted); Assert.NotNull(s.DeletedAt); });
        Assert.All(units, u => { Assert.True(u.IsDeleted); Assert.NotNull(u.DeletedAt); });

        Assert.Null(await db.WorkOrders.GetByIdAsync(wo.Id));
        Assert.Null(await db.WorkOrders.GetDetailAsync(wo.Id));
        Assert.DoesNotContain(await db.WorkOrders.GetAllAsync(), w => w.Id == wo.Id);
        Assert.Empty(await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).ToListAsync());
        Assert.Empty(await db.Context.PackingUnits.Where(p => p.WorkOrderId == wo.Id).ToListAsync());
        Assert.False(await db.WorkOrders.DeleteAsync(wo.Id));
    }

    [Fact]
    public async Task SerialRange_StaysReserved_AfterItsWorkOrderWasDeleted()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1);

        await Assert.ThrowsAsync<ConflictException>(() => db.CreateWorkOrderAsync(quantity: 10, serialStart: 5));

        await db.WorkOrders.DeleteAsync(wo.Id);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.CreateWorkOrderAsync(quantity: 10, serialStart: 1));
        Assert.Contains("used or reserved", ex.Message);
        Assert.DoesNotContain(wo.Id.ToString(), ex.Message);
        await Assert.ThrowsAsync<ConflictException>(() => db.CreateWorkOrderAsync(quantity: 3, serialStart: 10)); // partial overlap
        Assert.Equal(0, await db.Context.SerialNumbers.CountAsync(s => s.WorkOrderId != wo.Id)); // nothing was created
    }

    [Fact]
    public async Task SerialRange_AfterDeletedRange_NonOverlappingIsAccepted()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1);
        await db.WorkOrders.DeleteAsync(wo.Id);

        var next = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 11);

        Assert.Equal(10, await db.Context.SerialNumbers.Where(s => s.WorkOrderId == next.Id).CountAsync());
    }

    [Fact]
    public async Task SerialRange_StaysReserved_WhenProductIsDeletedAndRecreatedWithSameGtin()
    {
        using var db = new TestDb();
        var oldProduct = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = NewGtin, Name = "P" });
        var wo = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1, productId: oldProduct.Id);
        await db.WorkOrders.DeleteAsync(wo.Id);
        Assert.True(await db.Products.DeleteAsync(oldProduct.Id));
        var newProduct = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = NewGtin, Name = "P again" });
        Assert.NotEqual(oldProduct.Id, newProduct.Id);

        await Assert.ThrowsAsync<ConflictException>(
            () => db.CreateWorkOrderAsync(quantity: 10, serialStart: 1, productId: newProduct.Id));
        await db.CreateWorkOrderAsync(quantity: 10, serialStart: 11, productId: newProduct.Id);
    }

    [Fact]
    public async Task SerialRange_OfDeletedWorkOrder_DoesNotBlockADifferentGtin()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1, productId: TestDb.SeedProduct1Id);
        await db.WorkOrders.DeleteAsync(wo.Id);

        var other = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1, productId: TestDb.SeedProduct2Id);

        Assert.Equal(10, await db.Context.SerialNumbers.Where(s => s.WorkOrderId == other.Id).CountAsync());
    }

    [Fact]
    public async Task Reset_SoftDeletesPackingUnits_AndRestoresSerialsAsBefore()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 15);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.True(await db.WorkOrders.ResetWorkOrderAsync(wo.Id));

        var units = await db.Context.PackingUnits.IgnoreQueryFilters().Where(p => p.WorkOrderId == wo.Id).ToListAsync();
        Assert.Equal(3, units.Count);
        Assert.All(units, u => Assert.True(u.IsDeleted));
        Assert.Empty(await db.Context.PackingUnits.Where(p => p.WorkOrderId == wo.Id).ToListAsync());
        var serials = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).ToListAsync();
        Assert.Equal(15, serials.Count);
        Assert.All(serials, s => { Assert.Equal(SerialNumberStatus.Generated, s.Status); Assert.Null(s.PackingUnitId); Assert.False(s.IsDeleted); });
        db.Context.ChangeTracker.Clear(); // read like a new request would
        var detail = await db.WorkOrders.GetDetailAsync(wo.Id);
        Assert.Equal(WorkOrderStatus.Created, detail!.Status);
        Assert.Equal(0, detail.TotalBoxes);
        Assert.Equal(0, detail.AggregatedSerials);
    }

    [Fact]
    public async Task Reaggregation_SoftDeletesOldUnits_AndNeverReissuesTheirSsccs()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 15);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var oldSsccs = (await db.Context.PackingUnits.Select(p => p.SSCC).ToListAsync()).ToHashSet();
        await db.VerifyAsync(wo.Id); // nothing new to verify; serials are aggregated -> re-aggregation needs Verified ones
        var serial = await db.Context.SerialNumbers.FirstAsync(s => s.WorkOrderId == wo.Id);
        serial.Status = SerialNumberStatus.Verified;
        await db.Context.SaveChangesAsync();

        var result = await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.Equal(1, result.TotalSerials);
        var live = await db.Context.PackingUnits.Where(p => p.WorkOrderId == wo.Id).ToListAsync();
        Assert.Equal(2, live.Count); // one box + one pallet
        Assert.All(live, u => Assert.DoesNotContain(u.SSCC, oldSsccs));
        var all = await db.Context.PackingUnits.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(5, all.Count);
        Assert.Equal(3, all.Count(u => u.IsDeleted));
        Assert.Equal(all.Count, all.Select(u => u.SSCC).Distinct().Count());
    }

    [Fact]
    public async Task Sscc_IsNotReissued_AfterWorkOrderDeletion()
    {
        using var db = new TestDb();
        var first = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 1);
        await db.VerifyAsync(first.Id);
        await db.Aggregation.AggregateWorkOrderAsync(first.Id);
        var oldSsccs = (await db.Context.PackingUnits.Select(p => p.SSCC).ToListAsync()).ToHashSet();
        await db.WorkOrders.DeleteAsync(first.Id);

        var second = await db.CreateWorkOrderAsync(quantity: 10, serialStart: 11); // serials of the deleted order stay reserved
        await db.VerifyAsync(second.Id);
        await db.Aggregation.AggregateWorkOrderAsync(second.Id);

        var newSsccs = await db.Context.PackingUnits.Select(p => p.SSCC).ToListAsync();
        Assert.Equal(2, newSsccs.Count);
        Assert.All(newSsccs, s => Assert.DoesNotContain(s, oldSsccs));
    }
}
