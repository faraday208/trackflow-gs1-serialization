using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// Pins the JSON contract end to end through the real HTTP pipeline (SQLite in memory): enums are their member names,
/// instants are ISO 8601 with an explicit +00:00 offset, the expiry is a calendar date.
/// </summary>
public class WireFormatTests
{
    // 2026-12-21T18:09:04.5721811+00:00 (the fraction has up to 7 digits and no trailing zeros)
    private static readonly Regex UtcInstant = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?\+00:00$");

    private static async Task<JsonElement> GetJsonElementAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<JsonElement> ReadElementAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static void AssertString(string expected, JsonElement value)
    {
        Assert.Equal(JsonValueKind.String, value.ValueKind);
        Assert.Equal(expected, value.GetString());
    }

    private static void AssertUtcInstant(JsonElement value)
    {
        Assert.Equal(JsonValueKind.String, value.ValueKind);
        Assert.Matches(UtcInstant, value.GetString()!);
    }

    // --- enums ---

    [Fact]
    public async Task WorkOrder_Status_IsAMemberName_InCreateListGetAndDetail()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2);

        AssertString("Created", (await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}")).GetProperty("status"));
        var list = await GetJsonElementAsync(client, "/api/workorders");
        AssertString("Created", list.EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == wo.Id).GetProperty("status"));
        var detail = await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}/detail");
        AssertString("Created", detail.GetProperty("status"));

        var created = await ReadElementAsync(await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = SeedProduct1Id, Quantity = 1, LotNumber = "WIRE-1", ExpiryDate = new DateOnly(2028, 6, 30), SerialStart = 900
        }), HttpStatusCode.Created);
        AssertString("Created", created.GetProperty("status"));
    }

    [Fact]
    public async Task SerialNumber_Status_AndPackingUnit_Type_AreMemberNames_ThroughTheWholeFlow()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 4, boxCapacity: 2, palletCapacity: 2);

        var generated = await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}/detail");
        Assert.All(generated.GetProperty("serialNumbers").EnumerateArray(), s => AssertString("Generated", s.GetProperty("status")));

        await VerifyAllAsync(client, wo.Id);
        var verified = await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}/detail");
        Assert.All(verified.GetProperty("serialNumbers").EnumerateArray(), s => AssertString("Verified", s.GetProperty("status")));

        // Explicit box and pallet: the 201 bodies carry the type
        var serialIds = verified.GetProperty("serialNumbers").EnumerateArray().Take(2).Select(s => s.GetProperty("id").GetGuid()).ToList();
        var box = await ReadElementAsync(await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", serialIds), HttpStatusCode.Created);
        AssertString("Box", box.GetProperty("type"));
        var pallet = await ReadElementAsync(
            await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { box.GetProperty("id").GetGuid() }), HttpStatusCode.Created);
        AssertString("Pallet", pallet.GetProperty("type"));

        // Aggregation of the rest: the work order is Completed, the hierarchy carries the types
        await client.PostAsync($"/api/workorders/{wo.Id}/reset", null);
        await VerifyAllAsync(client, wo.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null)).StatusCode);

        var aggregated = await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}/detail");
        AssertString("Completed", aggregated.GetProperty("status"));
        Assert.All(aggregated.GetProperty("serialNumbers").EnumerateArray(), s => AssertString("Aggregated", s.GetProperty("status")));
        var topLevel = aggregated.GetProperty("packingUnits").EnumerateArray().ToList();
        Assert.NotEmpty(topLevel);
        Assert.All(topLevel, p =>
        {
            AssertString("Pallet", p.GetProperty("type"));
            Assert.All(p.GetProperty("children").EnumerateArray(), c => AssertString("Box", c.GetProperty("type")));
        });
    }

    [Theory]
    [InlineData("Created")]
    [InlineData("InProgress")]
    [InlineData("Completed")]
    [InlineData("Cancelled")]
    public async Task UpdateStatus_AcceptsTheMemberName(string name)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var response = await client.PutAsync($"/api/workorders/{wo.Id}/status", RawJson($"\"{name}\""));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        AssertString(name, (await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}")).GetProperty("status"));
    }

    [Theory]
    [InlineData("2")]          // a number, even a defined one
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("\"2\"")]      // a number in a string
    [InlineData("\"Bogus\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    public async Task UpdateStatus_RejectsNumbersAndUnknownNames_With400ProblemDetails_AndStoresNothing(string body)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var response = await client.PutAsync($"/api/workorders/{wo.Id}/status", RawJson(body));

        Assert.Contains("See 'errors'", await ProblemDetailAsync(response, HttpStatusCode.BadRequest));
        AssertString("Created", (await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}")).GetProperty("status"));
    }

    // --- instants ---

    [Fact]
    public async Task Customer_And_Product_CreatedAt_CarryTheUtcOffset_AlsoForSeededRows()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var customer = await ReadElementAsync(
            await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "Wire Ltd", GLN = NewGln() }), HttpStatusCode.Created);
        AssertUtcInstant(customer.GetProperty("createdAt"));
        var product = await ReadElementAsync(await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = customer.GetProperty("id").GetGuid(), GTIN = NewGtin(), Name = "Wire Tablets" }), HttpStatusCode.Created);
        AssertUtcInstant(product.GetProperty("createdAt"));

        // A row read back from SQLite has DateTimeKind.Unspecified: it still is UTC, and the value must not move
        var seeded = await GetJsonElementAsync(client, $"/api/customers/{SeedCustomerId}");
        AssertString("2025-01-01T00:00:00+00:00", seeded.GetProperty("createdAt"));
        Assert.All((await GetJsonElementAsync(client, "/api/customers")).EnumerateArray(), c => AssertUtcInstant(c.GetProperty("createdAt")));
        Assert.All((await GetJsonElementAsync(client, "/api/products")).EnumerateArray(), p => AssertUtcInstant(p.GetProperty("createdAt")));
        AssertUtcInstant((await GetJsonElementAsync(client, $"/api/products/{product.GetProperty("id").GetGuid()}")).GetProperty("createdAt"));
    }

    [Fact]
    public async Task WorkOrder_CreatedAt_CarriesTheUtcOffset_InCreateListGetAndDetail_IncludingTheNestedMasterData()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        AssertUtcInstant((await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}")).GetProperty("createdAt"));
        Assert.All((await GetJsonElementAsync(client, "/api/workorders")).EnumerateArray(), w => AssertUtcInstant(w.GetProperty("createdAt")));
        var detail = await GetJsonElementAsync(client, $"/api/workorders/{wo.Id}/detail");
        AssertUtcInstant(detail.GetProperty("createdAt"));
        AssertUtcInstant(detail.GetProperty("product").GetProperty("createdAt"));
        AssertUtcInstant(detail.GetProperty("customer").GetProperty("createdAt"));

        // The instant is the one stored: a work order created now is within seconds of now
        Assert.InRange(wo.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(TimeSpan.Zero, wo.CreatedAt.Offset);
    }

    [Fact]
    public async Task PrintedAt_StartedAt_StoppedAt_CarryTheUtcOffset()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2);

        var print = await ReadElementAsync(await client.PostAsync($"/api/serialization/{wo.Id}/print", null), HttpStatusCode.OK);
        var details = print.GetProperty("details").EnumerateArray().ToList();
        Assert.Equal(2, details.Count);
        Assert.All(details, d => AssertUtcInstant(d.GetProperty("printedAt")));

        var start = await ReadElementAsync(await client.PostAsync($"/api/plc/{wo.Id}/start", null), HttpStatusCode.OK);
        AssertUtcInstant(start.GetProperty("startedAt"));
        Assert.Equal(JsonValueKind.Null, start.GetProperty("stoppedAt").ValueKind);
        var stop = await ReadElementAsync(await client.PostAsync($"/api/plc/{wo.Id}/stop", null), HttpStatusCode.OK);
        AssertUtcInstant(stop.GetProperty("startedAt"));
        AssertUtcInstant(stop.GetProperty("stoppedAt"));
        var status = await GetJsonElementAsync(client, $"/api/plc/{wo.Id}/status");
        AssertUtcInstant(status.GetProperty("startedAt"));
        AssertUtcInstant(status.GetProperty("stoppedAt"));
    }

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/api/health/live")]
    [InlineData("/api/health/ready")]
    [InlineData("/api/health/database")]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthTimestamp_CarriesTheUtcOffset(string url)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var report = await GetJsonElementAsync(client, url);

        AssertUtcInstant(report.GetProperty("timestamp"));
    }

    // --- expiry date ---

    [Theory]
    [InlineData("2028-01-01")]   // first day of the year: a shift to the previous day would change the year
    [InlineData("2028-02-29")]   // leap day
    [InlineData("2028-12-31")]   // last day of the year: a shift to the next day would change the year
    [InlineData("2030-06-15")]
    public async Task ExpiryDate_RoundTripsAsADate_WithoutShift(string date)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var yymmdd = DateOnly.ParseExact(date, "yyyy-MM-dd").ToString("yyMMdd");

        var created = await ReadElementAsync(await client.PostAsync("/api/workorders", RawJson(
            $"{{\"productId\":\"{SeedProduct1Id}\",\"quantity\":1,\"lotNumber\":\"EXP\",\"expiryDate\":\"{date}\"}}")), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        AssertString(date, created.GetProperty("expiryDate"));
        AssertString(date, (await GetJsonElementAsync(client, $"/api/workorders/{id}")).GetProperty("expiryDate"));
        AssertString(date, (await GetJsonElementAsync(client, "/api/workorders")).EnumerateArray()
            .Single(w => w.GetProperty("id").GetGuid() == id).GetProperty("expiryDate"));
        var detail = await GetJsonElementAsync(client, $"/api/workorders/{id}/detail");
        AssertString(date, detail.GetProperty("expiryDate"));

        // The element string (AI 17, YYMMDD) carries the same date
        Assert.Contains($"(17){yymmdd}(10)EXP", detail.GetProperty("serialNumbers")[0].GetProperty("gs1Barcode").GetString());

        // The stored column is that date at midnight
        using var scope = factory.Services.CreateScope();
        var stored = scope.ServiceProvider.GetRequiredService<AppDbContext>().WorkOrders.Single(w => w.Id == id).ExpiryDate;
        Assert.Equal(DateOnly.ParseExact(date, "yyyy-MM-dd").ToDateTime(TimeOnly.MinValue), stored);
    }

    [Fact]
    public async Task ExpiryDate_ReachesTheEpcisExportAndTheLabelsAsTheSameDate()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var created = await ReadElementAsync(await client.PostAsync("/api/workorders", RawJson(
            $"{{\"productId\":\"{SeedProduct1Id}\",\"quantity\":2,\"lotNumber\":\"EXP\",\"expiryDate\":\"2028-01-01\",\"boxCapacity\":2,\"palletCapacity\":1}}")),
            HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        await VerifyAllAsync(client, id);
        await client.PostAsync($"/api/workorders/{id}/aggregate", null);
        var detail = await GetJsonElementAsync(client, $"/api/workorders/{id}/detail");

        var epcis = await client.GetStringAsync($"/api/workorders/{id}/epcis");
        Assert.Contains("\"cbvmda:itemExpirationDate\":\"2028-01-01\"", epcis);

        var serialLabel = await client.GetStringAsync($"/api/serialization/{detail.GetProperty("serialNumbers")[0].GetProperty("id").GetGuid()}/label.zpl");
        Assert.Contains("(17) 280101", serialLabel);
        var palletId = detail.GetProperty("packingUnits")[0].GetProperty("id").GetGuid();
        var palletLabel = await client.GetStringAsync($"/api/packing-units/{palletId}/label.zpl");
        Assert.Contains("Expiry: 2028-01-01", palletLabel);
    }

    [Theory]
    [InlineData("\"2028-01-01T00:00:00\"")]
    [InlineData("\"2028-01-01T00:00:00Z\"")]
    [InlineData("\"2028-01-01T23:30:00+02:00\"")]
    [InlineData("\"2028-01-01 00:00:00\"")]
    [InlineData("20280101")]
    [InlineData("\"\"")]
    [InlineData("\"not a date\"")]
    public async Task ExpiryDate_WithATimeComponentOrAnotherShape_Is400_AndCreatesNothing(string value)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var before = (await GetJsonElementAsync(client, "/api/workorders")).GetArrayLength();

        var response = await client.PostAsync("/api/workorders", RawJson(
            $"{{\"productId\":\"{SeedProduct1Id}\",\"quantity\":1,\"lotNumber\":\"EXP\",\"expiryDate\":{value}}}"));

        Assert.Contains("See 'errors'", await ProblemDetailAsync(response, HttpStatusCode.BadRequest));
        Assert.Equal(before, (await GetJsonElementAsync(client, "/api/workorders")).GetArrayLength());
    }

    // --- OpenAPI document ---

    [Fact]
    public async Task Swagger_DescribesEnumsAsStringsWithTheirMemberNames()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var doc = await GetJsonElementAsync(client, "/swagger/v1/swagger.json");
        var schemas = doc.GetProperty("components").GetProperty("schemas");

        void AssertEnum(string name, params string[] members)
        {
            var schema = schemas.GetProperty(name);
            Assert.Equal("string", schema.GetProperty("type").GetString());
            Assert.Equal(members, schema.GetProperty("enum").EnumerateArray().Select(m => m.GetString()).ToArray());
        }

        AssertEnum("WorkOrderStatus", "Created", "InProgress", "Completed", "Cancelled");
        AssertEnum("SerialNumberStatus", "Generated", "Printed", "Verified", "Rejected", "Aggregated");
        AssertEnum("PackingUnitType", "Box", "Pallet");

        string Ref(JsonElement property) => property.GetProperty("$ref").GetString()!;
        Assert.Equal("#/components/schemas/WorkOrderStatus", Ref(schemas.GetProperty("WorkOrderDto").GetProperty("properties").GetProperty("status")));
        Assert.Equal("#/components/schemas/WorkOrderStatus", Ref(schemas.GetProperty("WorkOrderDetailDto").GetProperty("properties").GetProperty("status")));
        Assert.Equal("#/components/schemas/SerialNumberStatus", Ref(schemas.GetProperty("SerialNumberDto").GetProperty("properties").GetProperty("status")));
        Assert.Equal("#/components/schemas/PackingUnitType", Ref(schemas.GetProperty("PackingUnitDto").GetProperty("properties").GetProperty("type")));

        // The request body of PUT /status is the string enum, not an integer
        var body = doc.GetProperty("paths").GetProperty("/api/WorkOrders/{id}/status").GetProperty("put").GetProperty("requestBody")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        Assert.Equal("#/components/schemas/WorkOrderStatus", Ref(body));
    }

    [Fact]
    public async Task Swagger_DescribesTheExpiryAsADate_AndTheInstantsAsDateTimes()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var doc = await GetJsonElementAsync(client, "/swagger/v1/swagger.json");
        var schemas = doc.GetProperty("components").GetProperty("schemas");

        void AssertFormat(string schema, string property, string format, bool nullable = false)
        {
            var p = schemas.GetProperty(schema).GetProperty("properties").GetProperty(property);
            // OpenAPI 3.1: a nullable property is the type list ["null", "string"], not "nullable": true
            var type = p.GetProperty("type");
            var types = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()).Order().ToArray() : [type.GetString()];
            Assert.Equal(nullable ? ["null", "string"] : ["string"], types);
            Assert.Equal(format, p.GetProperty("format").GetString());
        }

        AssertFormat("CreateWorkOrderDto", "expiryDate", "date");
        AssertFormat("WorkOrderDto", "expiryDate", "date");
        AssertFormat("WorkOrderDetailDto", "expiryDate", "date");
        AssertFormat("WorkOrderDto", "createdAt", "date-time");
        AssertFormat("WorkOrderDetailDto", "createdAt", "date-time");
        AssertFormat("CustomerDto", "createdAt", "date-time");
        AssertFormat("ProductDto", "createdAt", "date-time");
        AssertFormat("PrintResult", "printedAt", "date-time");
        AssertFormat("PLCStatus", "startedAt", "date-time", nullable: true);
        AssertFormat("PLCStatus", "stoppedAt", "date-time", nullable: true);
        AssertFormat("HealthReportDto", "timestamp", "date-time");
    }
}
