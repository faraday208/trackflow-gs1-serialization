using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

public class EpcisControllerTests
{
    private static async Task<(JsonElement Document, HttpResponseMessage Response)> GetAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"/api/workorders/{id}/epcis");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement, response);
    }

    [Fact]
    public async Task Export_AfterTheWholeLine_ReturnsJsonLdWithAllThreeEventKinds()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client);
        var product = await CreateProductAsync(client, customer.Id);
        var wo = await CreateWorkOrderAsync(client, product.Id, quantity: 5, boxCapacity: 2, palletCapacity: 2);
        await VerifyAllAsync(client, wo.Id);
        (await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null)).EnsureSuccessStatusCode();

        var (document, response) = await GetAsync(client, wo.Id);

        Assert.Equal("application/ld+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("EPCISDocument", document.GetProperty("type").GetString());
        var events = document.GetProperty("epcisBody").GetProperty("eventList").EnumerateArray().ToList();
        var steps = events.Select(e => e.GetProperty("bizStep").GetString()).Distinct().ToList();
        Assert.Equal(new[] { "commissioning", "inspecting", "packing" }, steps);
        var gtin = product.GTIN.PadLeft(14, '0');
        var commissioned = events.Where(e => e.GetProperty("bizStep").GetString() == "commissioning")
            .SelectMany(e => e.GetProperty("epcList").EnumerateArray().Select(x => x.GetString())).ToList();
        Assert.Equal(5, commissioned.Count);
        Assert.All(commissioned, x => Assert.StartsWith($"https://id.gs1.org/01/{gtin}/21/", x));
        var location = $"https://id.gs1.org/414/{customer.GLN}";
        Assert.All(events, e => Assert.Equal(location, e.GetProperty("readPoint").GetProperty("id").GetString()));
        Assert.Equal(3 + 2, events.Count(e => e.GetProperty("bizStep").GetString() == "packing")); // 3 boxes + 2 pallets
    }

    [Fact]
    public async Task Export_ContentTypeDoesNotDependOnTheAcceptHeader()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var (_, response) = await GetAsync(client, SeedWorkOrderId);

        Assert.Equal("application/ld+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Export_SeededWorkOrderWithoutSerials_HasAnEmptyEventList()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var (document, _) = await GetAsync(client, SeedWorkOrderId);

        Assert.Equal(0, document.GetProperty("epcisBody").GetProperty("eventList").GetArrayLength());
    }

    [Fact]
    public async Task Export_UnknownWorkOrder_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workorders/{Guid.NewGuid()}/epcis")).StatusCode);
    }

    [Fact]
    public async Task Export_DeletedWorkOrder_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client);
        var product = await CreateProductAsync(client, customer.Id);
        var wo = await CreateWorkOrderAsync(client, product.Id);
        (await client.DeleteAsync($"/api/workorders/{wo.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workorders/{wo.Id}/epcis")).StatusCode);
    }

    [Fact]
    public async Task Export_AfterReset_HasNoEvents()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client);
        var product = await CreateProductAsync(client, customer.Id);
        var wo = await CreateWorkOrderAsync(client, product.Id, quantity: 3);
        await VerifyAllAsync(client, wo.Id);
        var (before, _) = await GetAsync(client, wo.Id);
        Assert.True(before.GetProperty("epcisBody").GetProperty("eventList").GetArrayLength() > 0);

        (await client.PostAsync($"/api/workorders/{wo.Id}/reset", null)).EnsureSuccessStatusCode();

        var (after, _) = await GetAsync(client, wo.Id);
        Assert.Equal(0, after.GetProperty("epcisBody").GetProperty("eventList").GetArrayLength());
    }

    [Fact]
    public async Task Export_IsAnonymousEvenWhenAnApiKeyIsConfigured()
    {
        using var factory = new ApiFactory("test-" + Guid.NewGuid().ToString("N"), "Production");
        using var client = factory.CreateClient(); // no X-Api-Key header

        var (document, _) = await GetAsync(client, SeedWorkOrderId);

        Assert.Equal("EPCISDocument", document.GetProperty("type").GetString());
    }
}
