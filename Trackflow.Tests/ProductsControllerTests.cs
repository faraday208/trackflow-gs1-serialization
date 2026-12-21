using System.Net;
using System.Net.Http.Json;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

public class ProductsControllerTests
{
    [Fact]
    public async Task List_ReturnsSeededProducts_OrderedByName_WithCustomerName()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var products = await (await client.GetAsync("/api/products")).ExpectAsync<List<ProductDto>>(HttpStatusCode.OK);

        Assert.Equal(new[] { "Demo Product 1", "Demo Product 2" }, products.Select(p => p.Name));
        Assert.All(products, p =>
        {
            Assert.Equal(SeedCustomerId, p.CustomerId);
            Assert.Equal("Demo Company Ltd.", p.CustomerName);
        });
        Assert.Equal("08690000000012", products[0].GTIN);
    }

    [Fact]
    public async Task Create_Returns201_StoresTheGtinAs14Digits_AndFillsCustomerName()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var gtin13 = NewGtin();

        var response = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = SeedCustomerId, GTIN = gtin13, Name = "New Product" });

        var created = await response.ExpectAsync<ProductDto>(HttpStatusCode.Created);
        Assert.Equal("0" + gtin13, created.GTIN);
        Assert.Equal("Demo Company Ltd.", created.CustomerName);
        Assert.Equal(SeedCustomerId, created.CustomerId);
        Assert.EndsWith($"/api/Products/{created.Id}", response.Headers.Location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("New Product", (await client.GetFromJsonAsync<ProductDto>(response.Headers.Location))!.Name);
    }

    [Fact]
    public async Task GetById_Unknown_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/products/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task GetByCustomer_ReturnsOnlyThatCustomersProducts_AndAnEmptyListForUnknownCustomers()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var other = await CreateCustomerAsync(client, "Other");
        var theirs = await CreateProductAsync(client, other.Id, "Zeta");
        await CreateProductAsync(client, other.Id, "Alpha");

        var mine = await client.GetFromJsonAsync<List<ProductDto>>($"/api/products/customer/{other.Id}");
        var seeded = await client.GetFromJsonAsync<List<ProductDto>>($"/api/products/customer/{SeedCustomerId}");
        var nobody = await (await client.GetAsync($"/api/products/customer/{Guid.NewGuid()}")).ExpectAsync<List<ProductDto>>(HttpStatusCode.OK);

        Assert.Equal(new[] { "Alpha", "Zeta" }, mine!.Select(p => p.Name));
        Assert.All(mine!, p => Assert.Equal(other.Id, p.CustomerId));
        Assert.Contains(mine!, p => p.Id == theirs.Id);
        Assert.Equal(2, seeded!.Count);
        Assert.Empty(nobody);
    }

    [Theory]
    [InlineData("4006381333932")]  // wrong check digit
    [InlineData("12345")]          // too short
    [InlineData("")]
    public async Task Create_WithInvalidGtin_Is400(string gtin)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = SeedCustomerId, GTIN = gtin, Name = "Bad" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("GTIN is invalid", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_WithUnknownCustomer_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = Guid.NewGuid(), GTIN = NewGtin(), Name = "Orphan" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Customer not found", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_WithDuplicateGtin_Is400_EvenInAnotherLength()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = SeedCustomerId, GTIN = "8690000000012", Name = "Copy" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A product with this GTIN already exists", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Update_ChangesNameAndCustomer_AndReturnsTheProduct()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client, "Target");
        var product = await CreateProductAsync(client, SeedCustomerId, "Old name");

        var response = await client.PutAsJsonAsync($"/api/products/{product.Id}",
            new UpdateProductDto { CustomerId = customer.Id, GTIN = product.GTIN, Name = "New name" });

        var updated = await response.ExpectAsync<ProductDto>(HttpStatusCode.OK);
        Assert.Equal("New name", updated.Name);
        Assert.Equal(customer.Id, updated.CustomerId);
        Assert.Equal("Target", updated.CustomerName);
        Assert.Equal(product.GTIN, updated.GTIN);
    }

    [Fact]
    public async Task Update_Unknown_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync($"/api/products/{Guid.NewGuid()}",
            new UpdateProductDto { CustomerId = SeedCustomerId, GTIN = NewGtin(), Name = "x" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Update_ToUnknownCustomerOrInvalidGtin_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var product = await CreateProductAsync(client, SeedCustomerId);

        var unknownCustomer = await client.PutAsJsonAsync($"/api/products/{product.Id}",
            new UpdateProductDto { CustomerId = Guid.NewGuid(), GTIN = product.GTIN, Name = "x" });
        var invalidGtin = await client.PutAsJsonAsync($"/api/products/{product.Id}",
            new UpdateProductDto { CustomerId = SeedCustomerId, GTIN = "123", Name = "x" });

        Assert.Equal(HttpStatusCode.BadRequest, unknownCustomer.StatusCode);
        Assert.Equal("Customer not found", await unknownCustomer.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, invalidGtin.StatusCode);
    }

    [Fact]
    public async Task Update_GtinOfProductWithWorkOrders_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        // The seeded product 1 has the seeded work order
        var response = await client.PutAsJsonAsync($"/api/products/{SeedProduct1Id}",
            new UpdateProductDto { CustomerId = SeedCustomerId, GTIN = NewGtin(), Name = "Demo Product 1" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("cannot be changed", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Delete_Returns204_ThenTheProductIsGone_AndASecondDeleteIs404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var product = await CreateProductAsync(client, SeedCustomerId);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/products/{product.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/products/{product.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/products/{product.Id}")).StatusCode);
    }

    [Fact]
    public async Task Delete_ProductWithWorkOrders_Is400_AndTheProductStays()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.DeleteAsync($"/api/products/{SeedProduct1Id}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("has work orders", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/products/{SeedProduct1Id}")).StatusCode);
    }
}
