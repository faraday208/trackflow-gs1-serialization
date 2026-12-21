using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Http;

namespace Trackflow.Client.Services;

public class ApiClient
{
    private readonly HttpClient _httpClient;
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        // The API writes enums as their member names ("Completed")
        Converters = { new JsonStringEnumConverter() }
    };

    public ApiClient(string baseUrl = "http://localhost:5101")
    {
        _httpClient = new HttpClient { BaseAddress = new Uri(baseUrl) };

        // Optional API key for protected servers: set the TRACKFLOW_API_KEY environment variable before starting the client
        var apiKey = Environment.GetEnvironmentVariable("TRACKFLOW_API_KEY");
        if (!string.IsNullOrWhiteSpace(apiKey))
            _httpClient.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
    }

    // A GET that turns an error answer (problem+json) into an ApiException carrying the server's message
    private static async Task<T?> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<T>(_jsonOptions);
    }

    public string BaseUrl => _httpClient.BaseAddress?.ToString() ?? "";

    public async Task<HealthReportDto?> TestConnectionAsync(string url)
    {
        using var testClient = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/')) };
        return await GetAsync<HealthReportDto>(testClient, "/health");
    }

    // Health
    public async Task<HealthReportDto?> GetHealthAsync()
    {
        return await GetAsync<HealthReportDto>(_httpClient, "/health");
    }

    // Customers
    public async Task<List<CustomerDto>> GetCustomersAsync()
    {
        return await GetAsync<List<CustomerDto>>(_httpClient, "/api/customers") ?? new();
    }

    public async Task<CustomerDto?> CreateCustomerAsync(CreateCustomerDto dto)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/customers", dto);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<CustomerDto>(_jsonOptions);
    }

    public async Task<string> GenerateGLNAsync()
    {
        var response = await GetAsync<JsonElement>(_httpClient, "/api/customers/generate-gln");
        return response.GetProperty("gln").GetString() ?? "";
    }

    public async Task<CustomerDto?> UpdateCustomerAsync(Guid id, CreateCustomerDto dto)
    {
        var response = await _httpClient.PutAsJsonAsync($"/api/customers/{id}", dto);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<CustomerDto>(_jsonOptions);
    }

    public async Task DeleteCustomerAsync(Guid id)
    {
        var response = await _httpClient.DeleteAsync($"/api/customers/{id}");
        await ApiErrorReader.EnsureSuccessAsync(response);
    }

    // Products
    public async Task<List<ProductDto>> GetProductsAsync()
    {
        return await GetAsync<List<ProductDto>>(_httpClient, "/api/products") ?? new();
    }

    public async Task<ProductDto?> CreateProductAsync(CreateProductDto dto)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/products", dto);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<ProductDto>(_jsonOptions);
    }

    public async Task<ProductDto?> UpdateProductAsync(Guid id, CreateProductDto dto)
    {
        var response = await _httpClient.PutAsJsonAsync($"/api/products/{id}", dto);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<ProductDto>(_jsonOptions);
    }

    public async Task DeleteProductAsync(Guid id)
    {
        var response = await _httpClient.DeleteAsync($"/api/products/{id}");
        await ApiErrorReader.EnsureSuccessAsync(response);
    }

    // Work Orders
    public async Task<List<WorkOrderDto>> GetWorkOrdersAsync()
    {
        return await GetAsync<List<WorkOrderDto>>(_httpClient, "/api/workorders") ?? new();
    }

    public async Task<WorkOrderDetailDto?> GetWorkOrderDetailAsync(Guid id)
    {
        return await GetAsync<WorkOrderDetailDto>(_httpClient, $"/api/workorders/{id}/detail");
    }

    public async Task<WorkOrderDto?> CreateWorkOrderAsync(CreateWorkOrderDto dto)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/workorders", dto);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<WorkOrderDto>(_jsonOptions);
    }

    public async Task DeleteWorkOrderAsync(Guid id)
    {
        var response = await _httpClient.DeleteAsync($"/api/workorders/{id}");
        await ApiErrorReader.EnsureSuccessAsync(response);
    }

    public async Task<AggregationResultDto?> AggregateWorkOrderAsync(Guid id)
    {
        var response = await _httpClient.PostAsync($"/api/workorders/{id}/aggregate", null);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<AggregationResultDto>(_jsonOptions);
    }

    public async Task ResetWorkOrderAsync(Guid id)
    {
        var response = await _httpClient.PostAsync($"/api/workorders/{id}/reset", null);
        await ApiErrorReader.EnsureSuccessAsync(response);
    }

    // Serialization - Print
    public async Task<PrintBatchResult?> PrintSerialsAsync(Guid workOrderId, int? count = null)
    {
        var url = count.HasValue
            ? $"/api/serialization/{workOrderId}/print/{count.Value}"
            : $"/api/serialization/{workOrderId}/print";
        var response = await _httpClient.PostAsync(url, null);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<PrintBatchResult>(_jsonOptions);
    }

    // Serialization - Verify
    public async Task<VerifyBatchResult?> VerifySerialsAsync(Guid workOrderId)
    {
        var response = await _httpClient.PostAsync($"/api/serialization/{workOrderId}/verify", null);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<VerifyBatchResult>(_jsonOptions);
    }

    public async Task<VerifyResult?> RetryVerifyAsync(Guid serialId)
    {
        var response = await _httpClient.PostAsync($"/api/serialization/{serialId}/retry-verify", null);
        await ApiErrorReader.EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<VerifyResult>(_jsonOptions);
    }

    // Serialization - Status
    public async Task<ProductionStatus?> GetProductionStatusAsync(Guid workOrderId)
    {
        return await GetAsync<ProductionStatus>(_httpClient, $"/api/serialization/{workOrderId}/status");
    }
}
