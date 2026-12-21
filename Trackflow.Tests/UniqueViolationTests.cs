using Microsoft.EntityFrameworkCore;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;

namespace Trackflow.Tests;

/// <summary>
/// The helper must recognise exactly the unique violation of the index it is asked about. SQLite stands in for the
/// provider here; the SQL Server error numbers are exercised by scripts/race-check.sh against the real database.
/// </summary>
public class UniqueViolationTests
{
    private static Customer NewCustomer(string gln, Guid? id = null) =>
        new() { Id = id ?? Guid.NewGuid(), CompanyName = "C", GLN = gln };

    private static async Task<DbUpdateException> SaveFailureAsync(AppDbContext context)
        => await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

    [Fact]
    public async Task DuplicateGln_IsRecognisedAsViolationOfTheGlnIndex()
    {
        using var db = new TestDb();
        using var other = db.NewContext();
        other.Customers.Add(NewCustomer("8690000000005")); // the seed customer's GLN

        var ex = await SaveFailureAsync(other);

        Assert.True(other.IsUniqueViolation<Customer>(ex, nameof(Customer.GLN)));
    }

    [Fact]
    public async Task DuplicateGtin_IsRecognisedAsViolationOfTheGtinIndex()
    {
        using var db = new TestDb();
        using var other = db.NewContext();
        other.Products.Add(new Product { Id = Guid.NewGuid(), CustomerId = TestDb.SeedCustomerId, GTIN = "08690000000012", Name = "P" });

        var ex = await SaveFailureAsync(other);

        Assert.True(other.IsUniqueViolation<Product>(ex, nameof(Product.GTIN)));
        Assert.False(other.IsUniqueViolation<Customer>(ex, nameof(Customer.GLN)));
    }

    [Fact]
    public async Task DuplicatePrimaryKey_IsNotMistakenForTheGlnIndex()
    {
        using var db = new TestDb();
        using var other = db.NewContext();
        other.Customers.Add(NewCustomer("4006381333931", id: TestDb.SeedCustomerId)); // GLN is free, the key is not

        var ex = await SaveFailureAsync(other);

        Assert.False(other.IsUniqueViolation<Customer>(ex, nameof(Customer.GLN)));
        Assert.True(other.IsUniqueViolation<Customer>(ex, nameof(Customer.Id)));
    }

    [Fact]
    public async Task NotNullFailure_IsNotAUniqueViolation()
    {
        using var db = new TestDb();
        using var other = db.NewContext();
        other.Customers.Add(new Customer { Id = Guid.NewGuid(), CompanyName = null!, GLN = "4006381333931" });

        var ex = await SaveFailureAsync(other);

        Assert.False(other.IsUniqueViolation<Customer>(ex, nameof(Customer.GLN)));
        Assert.False(other.IsUniqueViolation<Customer>(ex, nameof(Customer.Id)));
    }

    [Fact]
    public async Task UnrelatedException_IsNotAUniqueViolation()
    {
        using var db = new TestDb();

        Assert.False(db.Context.IsUniqueViolation<Customer>(new InvalidOperationException("boom"), nameof(Customer.GLN)));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task DeletedGln_DoesNotViolateTheFilteredIndex()
    {
        using var db = new TestDb();
        var customer = await db.Customers.CreateAsync(new() { CompanyName = "C", GLN = "4006381333931" });
        Assert.True(await db.Customers.DeleteAsync(customer.Id));

        db.Context.Customers.Add(NewCustomer("4006381333931"));

        await db.Context.SaveChangesAsync(); // no exception: the index only covers live rows
    }

    [Fact]
    public void PropertyWithoutUniqueIndex_IsACodingError()
    {
        using var db = new TestDb();

        Assert.Throws<InvalidOperationException>(() =>
            db.Context.IsUniqueViolation<Customer>(new Exception(), nameof(Customer.CompanyName)));
        Assert.Throws<InvalidOperationException>(() =>
            db.Context.IsUniqueViolation<Customer>(new Exception(), "NoSuchProperty"));
    }
}
