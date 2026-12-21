using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Trackflow.Application.Exceptions;
using Trackflow.Application.Services;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

/// <summary>
/// Two requests with the same GLN / GTIN both pass the "not used yet" check; the unique index rejects the second write.
/// That request must get the same validation error as the sequential duplicate, not a 500. The stale check is simulated
/// by letting the "other request" write right before the loser's SaveChanges.
/// SQLite cannot interleave real transactions; the race-check script covers that on SQL Server.
/// </summary>
public class ConcurrentDuplicateTests
{
    private const string Gln = "4006381333931";
    private const string OtherGln = "5901234123457";
    private const string Gtin14 = "05901234123457";
    private const string Gtin = "5901234123457";

    /// <summary>Runs <paramref name="action"/> once, just before the first SaveChanges of the context it is attached to.</summary>
    private sealed class BeforeFirstSave : SaveChangesInterceptor
    {
        private readonly Func<AppDbContext, Task> _action;
        private bool _done;

        public BeforeFirstSave(Func<AppDbContext, Task> action) => _action = action;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await _action((AppDbContext)eventData.Context!);
            }

            return result;
        }
    }

    /// <summary>The competing product row, written inside the loser's own transaction on the shared test connection.</summary>
    private static Task InsertProductAsync(AppDbContext context, Guid customerId, string gtin) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO Products (Id, CustomerId, GTIN, Name, CreatedAt, IsDeleted) VALUES ({Guid.NewGuid()}, {customerId}, {gtin}, 'winner', {DateTime.UtcNow}, 0)");

    private static async Task<Guid> NewCustomerAsync(TestDb db, string gln)
        => (await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C", GLN = gln })).Id;

    [Fact]
    public async Task CreateCustomer_LosingTheGlnRace_GetsTheDuplicateValidationError()
    {
        using var db = new TestDb();
        using var loserContext = db.NewContext(new BeforeFirstSave(async _ =>
        {
            using var winner = db.NewContext();
            await new CustomerService(winner, db.GS1).CreateAsync(new CreateCustomerDto { CompanyName = "winner", GLN = Gln });
        }));

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            new CustomerService(loserContext, db.GS1).CreateAsync(new CreateCustomerDto { CompanyName = "loser", GLN = Gln }));

        Assert.Equal("A customer with this GLN already exists", ex.Message);
        var live = await db.Context.Customers.Where(c => c.GLN == Gln).ToListAsync();
        Assert.Equal("winner", Assert.Single(live).CompanyName);
    }

    [Fact]
    public async Task UpdateCustomer_LosingTheGlnRace_GetsTheDuplicateValidationError()
    {
        using var db = new TestDb();
        var id = await NewCustomerAsync(db, OtherGln);
        using var loserContext = db.NewContext(new BeforeFirstSave(async _ =>
        {
            using var winner = db.NewContext();
            await new CustomerService(winner, db.GS1).CreateAsync(new CreateCustomerDto { CompanyName = "winner", GLN = Gln });
        }));

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            new CustomerService(loserContext, db.GS1).UpdateAsync(id, new UpdateCustomerDto { CompanyName = "loser", GLN = Gln }));

        Assert.Equal("A customer with this GLN already exists", ex.Message);
        Assert.Equal(OtherGln, (await db.Context.Customers.AsNoTracking().SingleAsync(c => c.Id == id)).GLN);
    }

    [Fact]
    public async Task CreateProduct_LosingTheGtinRaceUnderAnotherCustomer_GetsTheDuplicateValidationError_AndRollsBack()
    {
        using var db = new TestDb();
        var otherCustomer = await NewCustomerAsync(db, Gln);
        using var loserContext = db.NewContext(new BeforeFirstSave(ctx => InsertProductAsync(ctx, otherCustomer, Gtin14)));

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            new ProductService(loserContext, db.GS1).CreateAsync(
                new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = Gtin, Name = "loser" }));

        Assert.Equal("A product with this GTIN already exists", ex.Message);
        Assert.Null(loserContext.Database.CurrentTransaction); // the parent-lock transaction is gone, nothing was retried
        // Rolled back with the transaction: neither the loser's product nor the simulated winner's insert survives
        Assert.Equal(0, await db.Context.Products.IgnoreQueryFilters().CountAsync(p => p.GTIN == Gtin14));
    }

    [Fact]
    public async Task UpdateProduct_LosingTheGtinRace_GetsTheDuplicateValidationError_AndKeepsItsGtin()
    {
        using var db = new TestDb();
        var otherCustomer = await NewCustomerAsync(db, Gln);
        using var loserContext = db.NewContext(new BeforeFirstSave(ctx => InsertProductAsync(ctx, otherCustomer, Gtin14)));

        // Product 2 of the seed data has never had a work order, so its GTIN may change
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            new ProductService(loserContext, db.GS1).UpdateAsync(
                TestDb.SeedProduct2Id,
                new UpdateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = Gtin, Name = "loser" }));

        Assert.Equal("A product with this GTIN already exists", ex.Message);
        Assert.Null(loserContext.Database.CurrentTransaction);
        var product = await db.Context.Products.AsNoTracking().SingleAsync(p => p.Id == TestDb.SeedProduct2Id);
        Assert.Equal("08690000000029", product.GTIN);
        Assert.Equal(0, await db.Context.Products.IgnoreQueryFilters().CountAsync(p => p.GTIN == Gtin14));
    }
}
