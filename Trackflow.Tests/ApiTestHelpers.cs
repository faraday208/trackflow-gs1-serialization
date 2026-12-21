using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trackflow.Application.GS1;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>Helpers for the HTTP tests: typed requests against the real pipeline and valid master data.</summary>
internal static class ApiTestHelpers
{
    public static readonly Guid SeedCustomerId = TestDb.SeedCustomerId;
    public static readonly Guid SeedProduct1Id = TestDb.SeedProduct1Id;
    public static readonly Guid SeedWorkOrderId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static int _counter;
    private static readonly GS1Service Gs1 = new();

    /// <summary>A valid GTIN-13 that no test has used before in this process.</summary>
    public static string NewGtin()
    {
        var body = "69" + (1_000_000_000L + Interlocked.Increment(ref _counter)).ToString();
        return body + Gs1.CalculateGLNCheckDigit(body);
    }

    /// <summary>A valid GLN-13 with a unique 7-digit company prefix.</summary>
    public static string NewGln()
    {
        var body = (5_000_000_000L + Interlocked.Increment(ref _counter) * 7).ToString().PadLeft(12, '7');
        return body + Gs1.CalculateGLNCheckDigit(body);
    }

    /// <summary>The wire format of the API as a client reads it: web defaults, enums as their member names.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static Task<T?> GetJsonAsync<T>(this HttpClient client, string? url) => client.GetFromJsonAsync<T>(url, Json);

    public static Task<T?> GetJsonAsync<T>(this HttpClient client, Uri? url) => client.GetFromJsonAsync<T>(url, Json);

    /// <summary>PUT of a work order status as the API expects it: the member name as a JSON string.</summary>
    public static Task<HttpResponseMessage> PutStatusAsync(this HttpClient client, Guid workOrderId, WorkOrderStatus status) =>
        client.PutAsJsonAsync($"/api/workorders/{workOrderId}/status", status, Json);

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(Json);
        Assert.NotNull(value);
        return value!;
    }

    public static async Task<T> ExpectAsync<T>(this HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return await response.ReadAsync<T>();
    }

    public static StringContent RawJson(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    public static async Task<CustomerDto> CreateCustomerAsync(HttpClient client, string name = "Acme Pharma")
    {
        var response = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = name, GLN = NewGln() });
        return await response.ExpectAsync<CustomerDto>(HttpStatusCode.Created);
    }

    public static async Task<ProductDto> CreateProductAsync(HttpClient client, Guid customerId, string name = "Demo Tablets 20mg")
    {
        var response = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = customerId, GTIN = NewGtin(), Name = name });
        return await response.ExpectAsync<ProductDto>(HttpStatusCode.Created);
    }

    public static async Task<WorkOrderDto> CreateWorkOrderAsync(
        HttpClient client, Guid productId, int quantity = 5, int boxCapacity = 2, int palletCapacity = 2, int serialStart = 1, string lot = "LOT2026A")
    {
        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = productId,
            Quantity = quantity,
            LotNumber = lot,
            ExpiryDate = new DateOnly(2028, 6, 30),
            SerialStart = serialStart,
            BoxCapacity = boxCapacity,
            PalletCapacity = palletCapacity
        });
        return await response.ExpectAsync<WorkOrderDto>(HttpStatusCode.Created);
    }

    public static Task<WorkOrderDetailDto> DetailAsync(HttpClient client, Guid workOrderId) =>
        client.GetJsonAsync<WorkOrderDetailDto>($"/api/workorders/{workOrderId}/detail")!;

    /// <summary>
    /// Takes every serial of a work order through print and camera. The simulation fails some jobs at random, so printing
    /// repeats until nothing is left in Generated and rejected units go through the manual check; the result is always Verified.
    /// </summary>
    public static async Task VerifyAllAsync(HttpClient client, Guid workOrderId)
    {
        for (var round = 0; round < 40; round++)
        {
            var printed = await (await client.PostAsync($"/api/serialization/{workOrderId}/print", null)).ReadAsync<PrintBatchResult>();
            if (printed.Total == 0)
                break;
        }

        await (await client.PostAsync($"/api/serialization/{workOrderId}/verify", null)).ReadAsync<VerifyBatchResult>();

        var detail = await DetailAsync(client, workOrderId);
        foreach (var rejected in detail.SerialNumbers.Where(s => s.Status == SerialNumberStatus.Rejected))
        {
            var retry = await (await client.PostAsync($"/api/serialization/{rejected.Id}/retry-verify", null)).ReadAsync<VerifyResult>();
            Assert.True(retry.Success);
        }

        detail = await DetailAsync(client, workOrderId);
        Assert.All(detail.SerialNumbers, s => Assert.Equal(SerialNumberStatus.Verified, s.Status));
    }

    /// <summary>
    /// Asserts the one error contract: the status, <c>application/problem+json</c> and a body with matching
    /// <c>status</c>, a <c>title</c> and a <c>detail</c>. Returns the <c>detail</c>.
    /// </summary>
    public static async Task<string> ProblemDetailAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        var detail = problem.GetProperty("detail").GetString();
        Assert.False(string.IsNullOrWhiteSpace(detail));
        return detail!;
    }

    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status) =>
        await ProblemDetailAsync(response, status);
}
