using Trackflow.Application.Exceptions;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

public class MasterDataValidationTests
{
    [Fact]
    public async Task CreateProduct_AcceptsValidGtin()
    {
        using var db = new TestDb();

        var product = await db.Products.CreateAsync(new CreateProductDto
        {
            CustomerId = TestDb.SeedCustomerId, GTIN = "4006381333931", Name = "P"
        });

        Assert.Equal("04006381333931", product.GTIN); // stored in 14-digit form
    }

    [Theory]
    [InlineData("4006381333932")]  // wrong check digit
    [InlineData("1234")]
    [InlineData("ABCDEFGHIJKLM")]
    [InlineData("")]
    public async Task CreateProduct_RejectsInvalidGtin(string gtin)
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = gtin, Name = "P" }));

        Assert.Contains("GTIN", ex.Message);
    }

    [Fact]
    public async Task UpdateProduct_RejectsInvalidGtin()
    {
        using var db = new TestDb();

        await Assert.ThrowsAsync<InvalidRequestException>(() => db.Products.UpdateAsync(TestDb.SeedProduct1Id,
            new UpdateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = "08690000000011", Name = "P" }));
    }

    [Fact]
    public async Task CreateCustomer_AcceptsValidGln()
    {
        using var db = new TestDb();

        var customer = await db.Customers.CreateAsync(new CreateCustomerDto
        {
            CompanyName = "C", GLN = "4006381333931"
        });

        Assert.Equal("4006381333931", customer.GLN);
    }

    [Theory]
    [InlineData("8690000000001")]   // wrong check digit
    [InlineData("869000000000")]    // 12 digits
    [InlineData("86900000000050")]  // 14 digits
    [InlineData("86900000000A5")]
    [InlineData("")]
    public async Task CreateCustomer_RejectsInvalidGln(string gln)
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() =>
            db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "C", GLN = gln }));

        Assert.Contains("GLN", ex.Message);
    }

    [Fact]
    public async Task CreateCustomer_RejectsDuplicateGlnWithConflict()
    {
        using var db = new TestDb();

        // 8690000000005 is the seeded customer's GLN
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "Other", GLN = "8690000000005" }));

        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UpdateCustomer_AllowsKeepingOwnGlnButRejectsAnotherCustomersGln()
    {
        using var db = new TestDb();
        var other = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "Other", GLN = "4006381333931" });

        var kept = await db.Customers.UpdateAsync(TestDb.SeedCustomerId,
            new UpdateCustomerDto { CompanyName = "Renamed", GLN = "8690000000005" });
        Assert.Equal("Renamed", kept!.CompanyName);

        await Assert.ThrowsAsync<ConflictException>(() => db.Customers.UpdateAsync(other.Id,
            new UpdateCustomerDto { CompanyName = "Other", GLN = "8690000000005" }));
    }

    [Fact]
    public void SeedData_UsesValidCheckDigits()
    {
        using var db = new TestDb();

        Assert.True(db.GS1.ValidateGLN(db.Context.Customers.Single().GLN));
        Assert.All(db.Context.Products.ToList(), p => Assert.True(db.GS1.ValidateGTIN(p.GTIN), p.GTIN));
    }

    [Fact]
    public async Task CreateProduct_StoresGtinAs14Digits_AndRejectsTheSameGtinInAnotherLength()
    {
        using var db = new TestDb();

        var product = await db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = "4006381333931", Name = "Short form" });
        Assert.Equal("04006381333931", product.GTIN);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = "04006381333931", Name = "Padded form" }));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task CreateProduct_RejectsDuplicateGtin()
    {
        using var db = new TestDb();

        // 08690000000012 is the first seeded product; the 13-digit form is a different string, so use the exact value
        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Products.CreateAsync(
            new CreateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = "08690000000012", Name = "Dup" }));

        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UpdateProduct_RejectsGtinOfAnotherProduct_ButAllowsKeepingItsOwn()
    {
        using var db = new TestDb();

        var kept = await db.Products.UpdateAsync(TestDb.SeedProduct1Id, new UpdateProductDto
        {
            CustomerId = TestDb.SeedCustomerId, GTIN = "08690000000012", Name = "Renamed"
        });
        Assert.Equal("Renamed", kept!.Name);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Products.UpdateAsync(TestDb.SeedProduct1Id,
            new UpdateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = "08690000000029", Name = "X" }));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UpdateProduct_UnknownCustomer_ThrowsCustomerNotFound_UnknownProduct_ReturnsNull()
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => db.Products.UpdateAsync(TestDb.SeedProduct1Id,
            new UpdateProductDto { CustomerId = Guid.NewGuid(), GTIN = "08690000000012", Name = "X" }));
        Assert.Contains("Customer not found", ex.Message);

        var missing = await db.Products.UpdateAsync(Guid.NewGuid(),
            new UpdateProductDto { CustomerId = TestDb.SeedCustomerId, GTIN = "08690000000012", Name = "X" });
        Assert.Null(missing);
    }
}
