using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Http;

namespace Trackflow.Web.Services;

/// <summary>Every call the panel makes to the Trackflow API. Components never use <see cref="HttpClient"/> directly.</summary>
public sealed class TrackflowApi
{
    /// <summary>The wire format of the API: camelCase names, enums as their member names, dates as ISO text.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    private readonly HttpClient _http;

    public TrackflowApi(HttpClient http) => _http = http;

    /// <summary>Totals over every work order (serial numbers, boxes, pallets, rejected), for the overview above the list.</summary>
    public Task<StatsDto> GetStatsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<StatsDto>("api/stats", cancellationToken);

    public Task<List<WorkOrderDto>> GetWorkOrdersAsync(CancellationToken cancellationToken = default) =>
        GetAsync<List<WorkOrderDto>>("api/workorders", cancellationToken);

    public Task<WorkOrderDetailDto> GetWorkOrderDetailAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetAsync<WorkOrderDetailDto>($"api/workorders/{id}/detail", cancellationToken);

    public Task<List<ProductDto>> GetProductsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<List<ProductDto>>("api/products", cancellationToken);

    public Task<List<ProductDto>> GetProductsOfCustomerAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        GetAsync<List<ProductDto>>($"api/products/customer/{customerId}", cancellationToken);

    public Task<List<CustomerDto>> GetCustomersAsync(CancellationToken cancellationToken = default) =>
        GetAsync<List<CustomerDto>>("api/customers", cancellationToken);

    public Task<CustomerDto> GetCustomerAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetAsync<CustomerDto>($"api/customers/{id}", cancellationToken);

    /// <summary>Where a code (SSCC, serial number or GS1 element string) is, across all work orders.</summary>
    public Task<TraceResultDto> TraceAsync(string code, CancellationToken cancellationToken = default) =>
        GetAsync<TraceResultDto>($"api/trace?code={Uri.EscapeDataString(code)}", cancellationToken);

    public Task<MetaDto> GetMetaAsync(CancellationToken cancellationToken = default) =>
        GetAsync<MetaDto>("api/meta", cancellationToken);

    /// <summary>Who the session cookie of this browser belongs to. 404 when the deployment has no demo sign-in.</summary>
    public Task<SessionDto> GetSessionAsync(CancellationToken cancellationToken = default) =>
        GetAsync<SessionDto>("api/auth/session", cancellationToken);

    /// <summary>Signs in as the demo operator: the answer is 204 with a session cookie. 401 for wrong credentials, 429 after too many attempts.</summary>
    public Task LoginAsync(string email, string password, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/auth/login", new LoginDto { Email = email, Password = password }, cancellationToken);

    public Task LogoutAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/auth/logout", null, cancellationToken);

    public async Task<WorkOrderDto> CreateWorkOrderAsync(CreateWorkOrderDto order, CancellationToken cancellationToken = default) =>
        await SendAsync<WorkOrderDto>(HttpMethod.Post, "api/workorders", order, cancellationToken);

    public Task<PrintBatchResult> PrintAllAsync(Guid workOrderId, CancellationToken cancellationToken = default) =>
        SendAsync<PrintBatchResult>(HttpMethod.Post, $"api/serialization/{workOrderId}/print", null, cancellationToken);

    public Task<VerifyBatchResult> VerifyAllAsync(Guid workOrderId, CancellationToken cancellationToken = default) =>
        SendAsync<VerifyBatchResult>(HttpMethod.Post, $"api/serialization/{workOrderId}/verify", null, cancellationToken);

    public Task<AggregationResultDto> AggregateAsync(Guid workOrderId, CancellationToken cancellationToken = default) =>
        SendAsync<AggregationResultDto>(HttpMethod.Post, $"api/workorders/{workOrderId}/aggregate", null, cancellationToken);

    /// <summary>GS1 DataMatrix symbol of a serial number (SVG).</summary>
    public static string DataMatrixUrl(Guid serialId) => $"api/serialization/{serialId}/datamatrix";

    /// <summary>GS1-128 barcode (AI 00 + SSCC) of a box or pallet (SVG, bars only).</summary>
    public static string SsccBarcodeUrl(Guid packingUnitId) => $"api/packing-units/{packingUnitId}/barcode.svg";

    /// <summary>The real ZPL II label of a box or pallet.</summary>
    public static string PackingUnitZplUrl(Guid packingUnitId) => $"api/packing-units/{packingUnitId}/label.zpl";

    public static string SerialZplUrl(Guid serialId) => $"api/serialization/{serialId}/label.zpl";

    /// <summary>
    /// Every write of the panel goes through here. It carries the <c>X-Trackflow-Panel: 1</c> header that the API requires of a
    /// request authenticated by the session cookie (the browser sends the cookie on its own: same origin). No API key is involved.
    /// </summary>
    private async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(method, path, body, cancellationToken);
        await ApiErrorReader.EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(method, path, body, cancellationToken);
        await ApiErrorReader.EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException($"The API answered {path} with an empty body.");
    }

    private Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(PanelRequest.HeaderName, PanelRequest.HeaderValue);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: JsonOptions);
        return _http.SendAsync(request, cancellationToken);
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(path, cancellationToken);
        await ApiErrorReader.EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException($"The API answered {path} with an empty body.");
    }
}
