using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// Pins the error contract of the API through HTTP: every error is <c>application/problem+json</c> with status, title and
/// detail; 400 = the request is invalid, 404 = the resource addressed by the route does not exist, 409 = the request
/// conflicts with the current state.
/// </summary>
public class ApiErrorContractTests
{
    private const string AnyGuid = "99999999-9999-9999-9999-999999999999";

    // --- 404: every endpoint that addresses a resource by its route ---

    public static TheoryData<string, string, string?> RoutesOfMissingResources => new()
    {
        { "GET", "/api/customers/{id}", null },
        { "PUT", "/api/customers/{id}", """{"companyName":"x","gln":"8690000000005"}""" },
        { "DELETE", "/api/customers/{id}", null },
        { "GET", "/api/products/{id}", null },
        { "PUT", "/api/products/{id}", """{"customerId":"11111111-1111-1111-1111-111111111111","gtin":"8690000000012","name":"x"}""" },
        { "DELETE", "/api/products/{id}", null },
        { "GET", "/api/workorders/{id}", null },
        { "GET", "/api/workorders/{id}/detail", null },
        { "GET", "/api/workorders/{id}/epcis", null },
        { "PUT", "/api/workorders/{id}/status", "\"Completed\"" },
        { "POST", "/api/workorders/{id}/aggregate", null },
        { "POST", "/api/workorders/{id}/boxes", $"[\"{AnyGuid}\"]" },
        { "POST", "/api/workorders/{id}/pallets", $"[\"{AnyGuid}\"]" },
        { "POST", "/api/workorders/{id}/reset", null },
        { "DELETE", "/api/workorders/{id}", null },
        { "POST", "/api/serialization/{id}/print", null },
        { "POST", "/api/serialization/{id}/print/3", null },
        { "POST", "/api/serialization/{id}/verify", null },
        { "POST", "/api/serialization/{id}/verify-single", null },     // answered 200 with success=false before
        { "POST", "/api/serialization/{id}/retry-verify", null },      // answered 200 with success=false before
        { "GET", "/api/serialization/{id}/status", null },
        { "GET", "/api/serialization/{id}/datamatrix", null },
        { "GET", "/api/serialization/{id}/label.zpl", null },
        { "GET", "/api/packing-units/{id}/label.zpl", null },
        { "POST", "/api/plc/{id}/start", null },
        { "POST", "/api/plc/{id}/stop", null },
        { "GET", "/api/plc/{id}/status", null },                       // answered 200 "not started" before
        { "POST", "/api/plc/pallet/{id}/complete", null },             // answered 200 false before
    };

    [Theory]
    [MemberData(nameof(RoutesOfMissingResources))]
    public async Task UnknownResourceInTheRoute_Is404_ProblemDetails(string method, string route, string? body)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), route.Replace("{id}", Guid.NewGuid().ToString()));
        if (body is not null)
            request.Content = RawJson(body);

        var response = await client.SendAsync(request);

        Assert.Contains("not found", await ProblemDetailAsync(response, HttpStatusCode.NotFound), StringComparison.OrdinalIgnoreCase);
    }

    // --- 400: the request itself is invalid ---

    [Fact]
    public async Task InvalidValues_Are400_ProblemDetails()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var badGln = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "x", GLN = "123" });
        var badGtin = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = SeedCustomerId, GTIN = "123", Name = "x" });
        var badQuantity = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = SeedProduct1Id, Quantity = 0, LotNumber = "L", ExpiryDate = new DateOnly(2028, 1, 1)
        });
        var badStatus = await client.PutAsJsonAsync($"/api/workorders/{SeedWorkOrderId}/status", 99);
        var badParse = await client.PostAsJsonAsync("/api/gs1/parse", new ParseGS1Dto { Data = "(99)12345" });
        var malformedJson = await client.PostAsync("/api/customers", RawJson("{\"companyName\":"));
        var missingBody = await client.PostAsync("/api/workorders/" + SeedWorkOrderId + "/boxes", RawJson("null"));

        Assert.Contains("GLN is invalid", await ProblemDetailAsync(badGln, HttpStatusCode.BadRequest));
        Assert.Contains("GTIN is invalid", await ProblemDetailAsync(badGtin, HttpStatusCode.BadRequest));
        Assert.Contains("Quantity", await ProblemDetailAsync(badQuantity, HttpStatusCode.BadRequest));
        Assert.Contains("See 'errors'", await ProblemDetailAsync(badStatus, HttpStatusCode.BadRequest)); // a number is not a status name
        Assert.Contains("Unknown or unsupported AI", await ProblemDetailAsync(badParse, HttpStatusCode.BadRequest));
        Assert.Contains("See 'errors'", await ProblemDetailAsync(malformedJson, HttpStatusCode.BadRequest));
        await AssertProblemAsync(missingBody, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ResourceMissingInTheBody_Is400_NotFoundIsReservedForTheRoute()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2);

        var productOfUnknownCustomer = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = Guid.NewGuid(), GTIN = NewGtin(), Name = "x" });
        var workOrderOfUnknownProduct = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = Guid.NewGuid(), Quantity = 1, LotNumber = "L", ExpiryDate = new DateOnly(2028, 1, 1)
        });
        var boxOfUnknownSerial = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", new[] { Guid.NewGuid() });
        var palletOfUnknownBox = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { Guid.NewGuid() });
        var emptyBox = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", Array.Empty<Guid>());

        Assert.Equal("Customer not found", await ProblemDetailAsync(productOfUnknownCustomer, HttpStatusCode.BadRequest));
        Assert.Equal("Product not found", await ProblemDetailAsync(workOrderOfUnknownProduct, HttpStatusCode.BadRequest));
        await AssertProblemAsync(boxOfUnknownSerial, HttpStatusCode.BadRequest);
        await AssertProblemAsync(palletOfUnknownBox, HttpStatusCode.BadRequest);
        await AssertProblemAsync(emptyBox, HttpStatusCode.BadRequest);
    }

    // --- 409: valid request, conflicting state ---

    [Fact]
    public async Task DuplicatesAndParentsWithChildren_Are409_ProblemDetails()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var duplicateGln = await client.PostAsJsonAsync("/api/customers",
            new CreateCustomerDto { CompanyName = "x", GLN = "8690000000005" });
        var duplicateGtin = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = SeedCustomerId, GTIN = "8690000000012", Name = "x" });
        var customerWithProducts = await client.DeleteAsync($"/api/customers/{SeedCustomerId}");
        var productWithWorkOrders = await client.DeleteAsync($"/api/products/{SeedProduct1Id}");
        var gtinOfProductWithWorkOrders = await client.PutAsJsonAsync($"/api/products/{SeedProduct1Id}",
            new UpdateProductDto { CustomerId = SeedCustomerId, GTIN = NewGtin(), Name = "x" });

        Assert.Contains("already exists", await ProblemDetailAsync(duplicateGln, HttpStatusCode.Conflict));
        Assert.Contains("already exists", await ProblemDetailAsync(duplicateGtin, HttpStatusCode.Conflict));
        Assert.Contains("has products", await ProblemDetailAsync(customerWithProducts, HttpStatusCode.Conflict));
        Assert.Contains("has work orders", await ProblemDetailAsync(productWithWorkOrders, HttpStatusCode.Conflict));
        Assert.Contains("cannot be changed", await ProblemDetailAsync(gtinOfProductWithWorkOrders, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task WorkOrderStateRefusals_Are409_ProblemDetails()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var product = await CreateProductAsync(client, SeedCustomerId);
        var wo = await CreateWorkOrderAsync(client, product.Id, quantity: 2, boxCapacity: 1, serialStart: 1);

        var overlap = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = product.Id, Quantity = 2, LotNumber = "L2", ExpiryDate = new DateOnly(2028, 1, 1), SerialStart = 2
        });
        var nothingVerified = await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);
        var notVerified = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes",
            new[] { (await DetailAsync(client, wo.Id)).SerialNumbers.First().Id });

        Assert.Contains("already used or reserved", await ProblemDetailAsync(overlap, HttpStatusCode.Conflict));
        Assert.Contains("No verified serial numbers", await ProblemDetailAsync(nothingVerified, HttpStatusCode.Conflict));
        Assert.Contains("not eligible", await ProblemDetailAsync(notVerified, HttpStatusCode.Conflict));
    }

    [Theory]
    [InlineData(WorkOrderStatus.Completed)]
    [InlineData(WorkOrderStatus.Cancelled)]
    public async Task StartingProductionOnAFinishedWorkOrder_Is409(WorkOrderStatus finished)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutStatusAsync(wo.Id, finished)).StatusCode);

        var response = await client.PostAsync($"/api/plc/{wo.Id}/start", null);

        Assert.Contains(finished.ToString(), await ProblemDetailAsync(response, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task BoxAlreadyOnAPallet_Is409_ButABoxThatDoesNotExistIs400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2, boxCapacity: 1, palletCapacity: 2);
        await VerifyAllAsync(client, wo.Id);
        var serials = (await DetailAsync(client, wo.Id)).SerialNumbers;
        var box1 = await (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", new[] { serials[0].Id })).ReadAsync<PackingUnitDto>();
        var box2 = await (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", new[] { serials[1].Id })).ReadAsync<PackingUnitDto>();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { box1.Id, box2.Id })).StatusCode);

        var again = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { box1.Id });
        var aggregatedSerial = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", new[] { serials[0].Id });

        Assert.Contains("not available", await ProblemDetailAsync(again, HttpStatusCode.Conflict));
        Assert.Contains("not eligible", await ProblemDetailAsync(aggregatedSerial, HttpStatusCode.Conflict));
    }

    // --- 201 ---

    [Fact]
    public async Task CreatingBoxesAndPallets_Is201_WithALocationHeader()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2, boxCapacity: 2, palletCapacity: 1);
        await VerifyAllAsync(client, wo.Id);
        var serialIds = (await DetailAsync(client, wo.Id)).SerialNumbers.Select(s => s.Id).ToList();

        var box = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", serialIds);
        var boxDto = await box.ExpectAsync<PackingUnitDto>(HttpStatusCode.Created);
        var pallet = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { boxDto.Id });

        Assert.NotNull(box.Headers.Location);
        await pallet.ExpectAsync<PackingUnitDto>(HttpStatusCode.Created);
        Assert.NotNull(pallet.Headers.Location);
    }

    // --- other failures stay what they are ---

    [Fact]
    public async Task AnUnexpectedArgumentException_IsA500_AndDoesNotLeakItsMessage()
    {
        using var factory = new ApiFactory(null).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddTransient<IStartupFilter, ThrowingEndpointFilter>()));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/__throw-argument-exception");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("do-not-leak", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ApplicationErrors_HaveTheSameMembersAsFrameworkValidationErrors()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var notFound = await client.GetAsync($"/api/customers/{Guid.NewGuid()}");
        var conflict = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "x", GLN = "8690000000005" });
        var invalid = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "x", GLN = "123" });
        var validation = await client.PostAsync("/api/customers", RawJson("{\"companyName\":"));

        foreach (var response in new[] { notFound, conflict, invalid, validation })
        {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            foreach (var member in new[] { "type", "title", "status", "detail", "traceId" })
                Assert.True(problem.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String
                    || member == "status" && problem.TryGetProperty(member, out _), $"{member} missing in {problem}");
        }
    }

    [Theory]
    [InlineData("GET", "/api/nope")]
    [InlineData("GET", "/api/customers/not-a-guid")]
    [InlineData("DELETE", "/api/products/not-a-guid")]
    [InlineData("GET", "/api/health")]   // removed in 2.0: the health checks live at /health
    public async Task UnmatchedRouteAndBadIdSegment_AreProblemDetails(string method, string route)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), route));

        await AssertProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task StatusCodePages_LeavePanelAndHealthUntouched()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });

        var root = await client.GetAsync("/");
        var health = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Equal("text/html", root.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("application/json", health.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task RoutineErrors_AreNotLoggedAsUnhandledExceptions_ButAnUnexpectedExceptionIs()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new ApiFactory(null).WithWebHostBuilder(builder => builder
            .ConfigureLogging(logging => logging.AddProvider(logs))
            .ConfigureServices(services => services.AddTransient<IStartupFilter, ThrowingEndpointFilter>()));
        using var client = factory.CreateClient();

        await client.GetAsync($"/api/customers/{Guid.NewGuid()}");                                              // 404
        await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "x", GLN = "8690000000005" }); // 409
        await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "x", GLN = "123" });  // 400
        await client.GetAsync("/api/nope");                                                                     // 404 without endpoint

        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Error);

        var response = await client.GetAsync("/api/__throw-argument-exception");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error
            && e.Category.StartsWith("Microsoft.AspNetCore.Diagnostics", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Swagger_DocumentsTheErrorContract()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var doc = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        JsonElement Responses(string path, string verb) => doc.GetProperty("paths").GetProperty(path).GetProperty(verb).GetProperty("responses");

        var boxes = Responses("/api/WorkOrders/{id}/boxes", "post");
        Assert.True(boxes.TryGetProperty("201", out _));
        Assert.False(boxes.TryGetProperty("200", out _));
        Assert.True(boxes.TryGetProperty("400", out _));
        Assert.True(boxes.TryGetProperty("404", out _));
        Assert.True(boxes.TryGetProperty("409", out _));
        Assert.True(Responses("/api/Customers/{id}", "put").TryGetProperty("409", out _));
        Assert.True(Responses("/api/PLC/{workOrderId}/status", "get").TryGetProperty("404", out _));

        var notFound = Responses("/api/Serialization/{serialId}/verify-single", "post").GetProperty("404");
        Assert.Equal("application/problem+json", Assert.Single(notFound.GetProperty("content").EnumerateObject()).Name);
        var ok = Responses("/api/Serialization/{serialId}/verify-single", "post").GetProperty("200");
        Assert.True(ok.GetProperty("content").TryGetProperty("application/json", out var okJson));
        Assert.Equal("#/components/schemas/VerifyResult", okJson.GetProperty("schema").GetProperty("$ref").GetString());
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Category, LogLevel Level, string Exception)> _entries = new();

        public IReadOnlyCollection<(string Category, LogLevel Level, string Exception)> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, System.Collections.Concurrent.ConcurrentQueue<(string, LogLevel, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((category, logLevel, exception?.GetType().Name ?? ""));
        }
    }

    /// <summary>Adds a path after the application pipeline that throws an ArgumentException the way a coding error would.</summary>
    // The path is under /api: any other extension-less address that matches no endpoint is the panel's
    private sealed class ThrowingEndpointFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use((context, nextMiddleware) => context.Request.Path == "/api/__throw-argument-exception"
                ? throw new ArgumentException("do-not-leak")
                : nextMiddleware(context));
        };
    }
}
