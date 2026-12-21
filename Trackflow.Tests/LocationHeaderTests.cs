using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// Every POST that creates a resource and answers 201 names the new resource in <c>Location</c>, and that URL answers 200.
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

    [Fact]
    public async Task CreateBoxAndPallet_Are201_WithALocationThatReturnsThePackingUnit()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2, boxCapacity: 2, palletCapacity: 1, serialStart: 8000);
        await VerifyAllAsync(client, wo.Id);
        var serialIds = (await DetailAsync(client, wo.Id)).SerialNumbers.Select(s => s.Id).ToList();

        var boxResponse = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", serialIds);
        var box = await boxResponse.ExpectAsync<PackingUnitDto>(HttpStatusCode.Created);
        await AssertLocationReturnsAsync(client, boxResponse, box.Id);
        Assert.EndsWith("/api/packing-units/" + box.Id, boxResponse.Headers.Location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        var palletResponse = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { box.Id });
        var pallet = await palletResponse.ExpectAsync<PackingUnitDto>(HttpStatusCode.Created);
        await AssertLocationReturnsAsync(client, palletResponse, pallet.Id);
        Assert.EndsWith("/api/packing-units/" + pallet.Id, palletResponse.Headers.Location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);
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
