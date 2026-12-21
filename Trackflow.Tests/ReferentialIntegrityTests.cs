using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// Services must never leave a live child under a soft-deleted parent. SQLite cannot show the interleavings themselves
/// (the race-check script does that on SQL Server); these tests pin the answers a request gets once the parent is gone,
/// including requests whose context still holds a stale copy of the parent.
/// </summary>
public class ReferentialIntegrityTests
{
    private const string Gln = "4006381333931";
    private const string Gtin = "4006381333931";

    private static async Task<CustomerDto> NewCustomerAsync(TestDb db) =>
        await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C", GLN = Gln });

    private static async Task<ProductDto> NewProductAsync(TestDb db, Guid customerId, string gtin = Gtin) =>
        await db.Products.CreateAsync(new CreateProductDto { CustomerId = customerId, GTIN = gtin, Name = "P" });

    [Fact]
    public async Task CreateProduct_ForCustomerDeletedByAnotherRequest_IsRejected_EvenWithStaleContext()
    {
        using var db = new TestDb();
        var customer = await NewCustomerAsync(db);
        var stale = await db.Context.Customers.SingleAsync(c => c.Id == customer.Id); // creator's context still tracks it as live

        using var other = db.NewContext();
        Assert.True(await new CustomerService(other, db.GS1).DeleteAsync(customer.Id));
        Assert.False(stale.IsDeleted);

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => NewProductAsync(db, customer.Id));

        Assert.Equal("Customer not found", ex.Message);
        Assert.Equal(0, await db.Context.Products.IgnoreQueryFilters().CountAsync(p => p.CustomerId == customer.Id));
    }

    [Fact]
    public async Task DeleteCustomer_AfterAnotherRequestAddedAProduct_IsRejected_EvenWithStaleContext()
    {
        using var db = new TestDb();
        var customer = await NewCustomerAsync(db);
        var stale = await db.Context.Customers.SingleAsync(c => c.Id == customer.Id);
        Assert.NotNull(stale);

        using var other = db.NewContext();
        await new ProductService(other, db.GS1).CreateAsync(
            new CreateProductDto { CustomerId = customer.Id, GTIN = Gtin, Name = "P" });

        await Assert.ThrowsAsync<ConflictException>(() => db.Customers.DeleteAsync(customer.Id));

        Assert.False((await db.Context.Customers.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == customer.Id)).IsDeleted);
    }

    [Fact]
    public async Task UpdateProduct_ToDeletedCustomer_IsRejected_AndProductStaysWhereItWas()
    {
        using var db = new TestDb();
        var customer = await NewCustomerAsync(db);
        await db.Customers.DeleteAsync(customer.Id);

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.Products.UpdateAsync(
            TestDb.SeedProduct1Id,
            new UpdateProductDto { CustomerId = customer.Id, GTIN = "08690000000012", Name = "Moved" }));

        Assert.Equal("Customer not found", ex.Message);
        var product = await db.Context.Products.AsNoTracking().SingleAsync(p => p.Id == TestDb.SeedProduct1Id);
        Assert.Equal(TestDb.SeedCustomerId, product.CustomerId);
    }

    [Fact]
    public async Task UpdateProduct_Unknown_Is404_BeforeTheCustomerIsLookedAt()
    {
        using var db = new TestDb();

        var result = await db.Products.UpdateAsync(
            Guid.NewGuid(), new UpdateProductDto { CustomerId = Guid.NewGuid(), GTIN = Gtin, Name = "P" });

        Assert.Null(result);
    }

    [Fact]
    public async Task UpdateProduct_ToLiveCustomer_StillWorks()
    {
        using var db = new TestDb();
        var customer = await NewCustomerAsync(db);

        var updated = await db.Products.UpdateAsync(
            TestDb.SeedProduct1Id,
            new UpdateProductDto { CustomerId = customer.Id, GTIN = "08690000000012", Name = "Moved" });

        Assert.Equal(customer.Id, updated!.CustomerId);
    }

    [Fact]
    public async Task CreateWorkOrder_ForProductDeletedByAnotherRequest_IsRejected_EvenWithStaleContext()
    {
        using var db = new TestDb();
        var product = await NewProductAsync(db, TestDb.SeedCustomerId);
        await db.Context.Products.SingleAsync(p => p.Id == product.Id);

        using var other = db.NewContext();
        Assert.True(await new ProductService(other, db.GS1).DeleteAsync(product.Id));

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.CreateWorkOrderAsync(5, productId: product.Id));

        Assert.Equal("Product not found", ex.Message);
        Assert.Equal(0, await db.Context.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.ProductId == product.Id));
    }

    [Fact]
    public async Task DeleteProduct_AfterAnotherRequestAddedAWorkOrder_IsRejected()
    {
        using var db = new TestDb();
        var product = await NewProductAsync(db, TestDb.SeedCustomerId);

        using var other = db.NewContext();
        await new WorkOrderService(other, db.GS1).CreateAsync(new CreateWorkOrderDto
        {
            ProductId = product.Id, Quantity = 3, LotNumber = "L", ExpiryDate = new DateOnly(2027, 6, 30),
            SerialStart = 1, BoxCapacity = 2, PalletCapacity = 2
        });

        await Assert.ThrowsAsync<ConflictException>(() => db.Products.DeleteAsync(product.Id));
    }

    [Fact]
    public async Task WorkOrderOperations_AfterAnotherRequestDeletedIt_CreateNothing()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(6, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        var serialIds = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).Select(s => s.Id).ToListAsync();
        db.Context.ChangeTracker.Clear();

        using var other = db.NewContext();
        Assert.True(await new WorkOrderService(other, db.GS1).DeleteAsync(wo.Id));

        await Assert.ThrowsAsync<NotFoundException>(() => db.Aggregation.AggregateWorkOrderAsync(wo.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => db.Aggregation.CreateBoxAsync(wo.Id, serialIds.Take(2).ToList()));
        await Assert.ThrowsAsync<InvalidRequestException>(() => db.Aggregation.CreatePalletAsync(wo.Id, new List<Guid>()));
        Assert.False(await db.WorkOrders.ResetWorkOrderAsync(wo.Id));
        Assert.False(await db.WorkOrders.DeleteAsync(wo.Id));

        Assert.Equal(0, await db.Context.PackingUnits.IgnoreQueryFilters().CountAsync(u => u.WorkOrderId == wo.Id));
    }

    [Fact]
    public async Task Aggregation_StillWorks_AndLeavesTheWorkOrderLive()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(6, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);

        var result = await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        Assert.Equal(3, result.TotalBoxes);
        Assert.Equal(2, result.TotalPallets);
        Assert.Equal(WorkOrderStatus.Completed, (await db.WorkOrders.GetByIdAsync(wo.Id))!.Status);
    }
}
