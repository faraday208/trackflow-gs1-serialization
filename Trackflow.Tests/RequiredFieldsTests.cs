using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// A request body that omits a field must be rejected, not bound to the type's default (a work order that expires
/// 0001-01-01). Every request DTO is exercised through the real pipeline: every required property missing, null and
/// all missing at once answers 400 problem details that name the field and change nothing; the optional properties
/// can be left out and take their documented default.
/// </summary>
public class RequiredFieldsTests
{
    /// <summary>One endpoint with a request body: how to send a complete valid body, which properties must be present, what must not change.</summary>
    private sealed record Endpoint(
        string Name, HttpMethod Method, Func<string> Url, Func<HttpClient, Task<JsonObject>> ValidBody, string[] Required, string[] Optional, string? StateUrl)
    {
        public override string ToString() => Name;
    }

    private static readonly Endpoint[] Endpoints =
    [
        new("POST /api/customers", HttpMethod.Post, () => "/api/customers",
            _ => Task.FromResult(new JsonObject { ["companyName"] = "Acme", ["gln"] = NewGln(), ["description"] = "d" }),
            ["companyName", "gln"], ["description"], "/api/customers"),
        new("PUT /api/customers/{id}", HttpMethod.Put, () => $"/api/customers/{SeedCustomerId}",
            _ => Task.FromResult(new JsonObject { ["companyName"] = "Acme 2", ["gln"] = "8690000000005", ["description"] = "d" }),
            ["companyName", "gln"], ["description"], $"/api/customers/{SeedCustomerId}"),
        new("POST /api/products", HttpMethod.Post, () => "/api/products",
            _ => Task.FromResult(new JsonObject { ["customerId"] = SeedCustomerId, ["gtin"] = NewGtin(), ["name"] = "Tablets" }),
            ["customerId", "gtin", "name"], [], "/api/products"),
        new("PUT /api/products/{id}", HttpMethod.Put, () => $"/api/products/{SeedProduct1Id}",
            async client =>
            {
                var current = (await client.GetJsonAsync<ProductDto>($"/api/products/{SeedProduct1Id}"))!;
                return new JsonObject { ["customerId"] = current.CustomerId, ["gtin"] = current.GTIN, ["name"] = "Renamed" };
            },
            ["customerId", "gtin", "name"], [], $"/api/products/{SeedProduct1Id}"),
        new("POST /api/workorders", HttpMethod.Post, () => "/api/workorders",
            _ => Task.FromResult(new JsonObject
            {
                ["productId"] = SeedProduct1Id, ["quantity"] = 3, ["lotNumber"] = "LOT1", ["expiryDate"] = "2028-01-31",
                ["serialStart"] = 5, ["boxCapacity"] = 4, ["palletCapacity"] = 3
            }),
            ["productId", "quantity", "lotNumber", "expiryDate"], ["serialStart", "boxCapacity", "palletCapacity"], "/api/workorders"),
        new("POST /api/gs1/parse", HttpMethod.Post, () => "/api/gs1/parse",
            _ => Task.FromResult(new JsonObject { ["data"] = "(01)04006381333931(21)0000000001" }),
            ["data"], [], null),
    ];

    private static Endpoint Find(string name) => Endpoints.Single(e => e.Name == name);

    public static IEnumerable<object[]> EndpointCases() => Endpoints.Select(e => new object[] { e.Name });

    public static IEnumerable<object[]> RequiredPropertyCases() =>
        Endpoints.SelectMany(e => e.Required.Select(p => new object[] { e.Name, p }));

    public static IEnumerable<object[]> OptionalPropertyCases() =>
        Endpoints.SelectMany(e => e.Optional.Select(p => new object[] { e.Name, p }));

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Endpoint endpoint, JsonObject body) =>
        await client.SendAsync(new HttpRequestMessage(endpoint.Method, endpoint.Url()) { Content = RawJson(body.ToJsonString()) });

    private static async Task<string> StateAsync(HttpClient client, Endpoint endpoint) =>
        endpoint.StateUrl is null ? "" : await client.GetStringAsync(endpoint.StateUrl);

    /// <summary>The names of the fields an error response complains about: the last segment of every key of <c>errors</c>.</summary>
    private static async Task<string[]> ErrorFieldsAsync(HttpResponseMessage response)
    {
        await ProblemDetailAsync(response, HttpStatusCode.BadRequest);
        var errors = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors");
        return errors.EnumerateObject().Select(e => e.Name.Split('.').Last()).ToArray();
    }

    private static bool Names(string[] fields, string jsonName) =>
        fields.Contains(jsonName, StringComparer.OrdinalIgnoreCase);

    [Theory]
    [MemberData(nameof(EndpointCases))]
    public async Task A_complete_body_is_accepted(string endpointName)
    {
        var endpoint = Find(endpointName);
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await SendAsync(client, endpoint, await endpoint.ValidBody(client));

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    [Theory]
    [MemberData(nameof(RequiredPropertyCases))]
    public async Task A_missing_required_property_is_a_400_that_names_it_and_changes_nothing(string endpointName, string property)
    {
        var endpoint = Find(endpointName);
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var body = await endpoint.ValidBody(client);
        body.Remove(property);
        var before = await StateAsync(client, endpoint);

        var response = await SendAsync(client, endpoint, body);

        var fields = await ErrorFieldsAsync(response);
        Assert.Single(fields); // exactly this field, nothing else
        Assert.True(Names(fields, property), string.Join(", ", fields));
        Assert.Equal(before, await StateAsync(client, endpoint));
    }

    [Theory]
    [MemberData(nameof(RequiredPropertyCases))]
    public async Task A_null_required_property_is_a_400_that_names_it_and_changes_nothing(string endpointName, string property)
    {
        var endpoint = Find(endpointName);
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var body = await endpoint.ValidBody(client);
        body[property] = null;
        var before = await StateAsync(client, endpoint);

        var response = await SendAsync(client, endpoint, body);

        Assert.True(Names(await ErrorFieldsAsync(response), property));
        Assert.Equal(before, await StateAsync(client, endpoint));
    }

    [Theory]
    [MemberData(nameof(EndpointCases))]
    public async Task An_empty_object_names_every_required_property_at_once(string endpointName)
    {
        var endpoint = Find(endpointName);
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var before = await StateAsync(client, endpoint);

        var response = await SendAsync(client, endpoint, new JsonObject());

        var fields = await ErrorFieldsAsync(response);
        Assert.All(endpoint.Required, property => Assert.True(Names(fields, property), $"{property} not named in {string.Join(", ", fields)}"));
        Assert.Equal(endpoint.Required.Length, fields.Length);
        Assert.DoesNotContain("dto", fields); // the body parameter itself is not reported as a second problem
        Assert.Equal(before, await StateAsync(client, endpoint));
    }

    [Theory]
    [MemberData(nameof(OptionalPropertyCases))]
    public async Task An_optional_property_can_be_left_out(string endpointName, string property)
    {
        var endpoint = Find(endpointName);
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var body = await endpoint.ValidBody(client);
        body.Remove(property);

        var response = await SendAsync(client, endpoint, body);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        switch (property)
        {
            case "description":
                Assert.Equal(JsonValueKind.Null, created.GetProperty("description").ValueKind);
                break;
            case "boxCapacity":
                Assert.Equal(10, created.GetProperty("boxCapacity").GetInt32());
                Assert.Equal(3, created.GetProperty("palletCapacity").GetInt32()); // the others keep what was sent
                break;
            case "palletCapacity":
                Assert.Equal(10, created.GetProperty("palletCapacity").GetInt32());
                Assert.Equal(4, created.GetProperty("boxCapacity").GetInt32());
                break;
            case "serialStart":
                var detail = await DetailAsync(client, created.GetProperty("id").GetGuid());
                Assert.Equal("0000000001", detail.SerialNumbers.Min(s => s.Serial));
                break;
            default:
                throw new InvalidOperationException($"no expectation for {property}");
        }
    }

    [Fact]
    public async Task A_work_order_without_an_expiry_date_is_not_created_with_0001_01_01()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var before = (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!.Count;

        var response = await client.PostAsync("/api/workorders", RawJson(
            $"{{\"productId\":\"{SeedProduct1Id}\",\"quantity\":3,\"lotNumber\":\"L\"}}"));

        Assert.Equal(["ExpiryDate"], await ErrorFieldsAsync(response));
        Assert.Equal(before, (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!.Count);
    }

    [Theory]
    [InlineData("{bad")]
    [InlineData("")]
    [InlineData("null")]
    public async Task An_unreadable_body_is_one_error_not_two(string body)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/customers", RawJson(body));

        var fields = await ErrorFieldsAsync(response);
        Assert.Single(fields);
        Assert.DoesNotContain("dto", fields);
    }

    [Fact]
    public async Task Empty_text_is_still_a_value_and_reaches_the_business_validation()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = SeedProduct1Id, Quantity = 1, LotNumber = "", ExpiryDate = new DateOnly(2028, 1, 1)
        });

        Assert.Contains("Lot number", await ProblemDetailAsync(response, HttpStatusCode.BadRequest));
    }
}
