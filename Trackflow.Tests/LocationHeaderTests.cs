using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// Every POST that creates a resource and answers 201 names the new resource in <c>Location</c>, and that URL answers 200.
/// (Boxes and pallets also answer 201 but have no endpoint of their own: see ApiErrorContractTests.)
/// </summary>
public class LocationHeaderTests
{
    [Fact]
    public async Task CreateCustomer_Is201_WithALocationThatReturnsTheCustomer()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "Location Ltd", GLN = NewGln() });

        var created = await response.ExpectAsync<CustomerDto>(HttpStatusCode.Created);
        await AssertLocationReturnsAsync(client, response, created.Id);
    }

    [Fact]
    public async Task CreateProduct_Is201_WithALocationThatReturnsTheProduct()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = SeedCustomerId, GTIN = NewGtin(), Name = "Location Tablets" });

        var created = await response.ExpectAsync<ProductDto>(HttpStatusCode.Created);
        await AssertLocationReturnsAsync(client, response, created.Id);
    }

    [Fact]
    public async Task CreateWorkOrder_Is201_WithALocationThatReturnsTheWorkOrder()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = SeedProduct1Id, Quantity = 3, LotNumber = "LOC-1", ExpiryDate = new DateOnly(2028, 1, 31),
            SerialStart = 7000, BoxCapacity = 2, PalletCapacity = 2
        });

        var created = await response.ExpectAsync<WorkOrderDto>(HttpStatusCode.Created);
        await AssertLocationReturnsAsync(client, response, created.Id);
    }

    private static async Task AssertLocationReturnsAsync(HttpClient client, HttpResponseMessage created, Guid id)
    {
        var location = created.Headers.Location;
        Assert.NotNull(location);
        Assert.EndsWith("/" + id, location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        var fetched = await client.GetAsync(location);

        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        using var body = JsonDocument.Parse(await fetched.Content.ReadAsStringAsync());
        Assert.Equal(id, body.RootElement.GetProperty("id").GetGuid());
    }
}
