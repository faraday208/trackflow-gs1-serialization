using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Trackflow.API.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

public class RateLimitOptionsTests
{
    [Fact]
    public void Defaults_AreOff()
    {
        var options = new RateLimitOptions();
        options.Validate();
        Assert.False(options.Enabled);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    public void Validate_WhenEnabled_RejectsNonPositiveValues(int permits, int writes, int window)
    {
        Assert.Throws<InvalidOperationException>(() =>
            new RateLimitOptions { Enabled = true, PermitLimit = permits, WriteLimit = writes, WindowSeconds = window }.Validate());
        new RateLimitOptions { Enabled = false, PermitLimit = permits, WriteLimit = writes, WindowSeconds = window }.Validate();
    }

    [Fact]
    public void ProxyAndLimitsValidation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new ProxyOptions { TrustForwardedHeaders = true, ForwardedForHeader = " " }.Validate());
        new ProxyOptions { TrustForwardedHeaders = false, ForwardedForHeader = " " }.Validate();
        new ProxyOptions().Validate();

        new LimitsOptions().Validate();
        new LimitsOptions { MaxWorkOrderQuantity = 1, MaxLiveWorkOrders = 1, MaxStoredSerialNumbers = 1, MaxRequestBodyBytes = 1 }.Validate();
        Assert.Throws<InvalidOperationException>(() => new LimitsOptions { MaxLiveWorkOrders = 0 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new LimitsOptions { MaxRequestBodyBytes = 0 }.Validate());
    }

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:1:2:3:4", "2001:db8:1:2::/64")]
    public void ClientKey_IsTheIpv4AddressOrTheIpv6Slash64(string address, string expected)
    {
        Assert.Equal(expected, RateLimiting.ClientKey(IPAddress.Parse(address)));
    }

    [Fact]
    public void ClientKey_WithoutAddress_IsASharedBucket()
    {
        Assert.Equal("unknown", RateLimiting.ClientKey(null));
    }
}

public class RateLimitTests
{
    private static ConfiguredApiFactory Limited(int permits = 5, int writes = 2, int window = 60, Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["RateLimit:Enabled"] = "true",
            ["RateLimit:PermitLimit"] = permits.ToString(),
            ["RateLimit:WriteLimit"] = writes.ToString(),
            ["RateLimit:WindowSeconds"] = window.ToString()
        };
        if (extra is not null)
            foreach (var (key, value) in extra)
                settings[key] = value;
        return new ConfiguredApiFactory(settings);
    }

    private static async Task<HttpStatusCode[]> GetManyAsync(HttpClient client, string path, int count)
    {
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < count; i++)
            codes.Add((await client.GetAsync(path)).StatusCode);
        return codes.ToArray();
    }

    [Fact]
    public async Task GeneralLimit_RejectsWith429ProblemJsonAndRetryAfter()
    {
        using var factory = Limited(permits: 5);
        var client = factory.CreateApiClient("198.51.100.1");

        Assert.All(await GetManyAsync(client, "/api/customers", 5), c => Assert.Equal(HttpStatusCode.OK, c));
        var rejected = await client.GetAsync("/api/customers");

        await ApiTestHelpers.AssertProblemAsync(rejected, HttpStatusCode.TooManyRequests);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        var retryAfter = rejected.Headers.RetryAfter?.Delta;
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter!.Value.TotalSeconds, 1, 60);
    }

    [Fact]
    public async Task WriteLimit_IsStricterThanTheGeneralLimit_AndReadsKeepWorking()
    {
        using var factory = Limited(permits: 50, writes: 2);
        var client = factory.CreateApiClient("198.51.100.2");
        // an invalid body is a 400, but it still counts as a write attempt
        var bad = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.PostAsync("/api/customers", bad)).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.PutAsync($"/api/customers/{Guid.NewGuid()}", bad)).StatusCode);
        var third = await client.DeleteAsync($"/api/customers/{Guid.NewGuid()}");

        await ApiTestHelpers.AssertProblemAsync(third, HttpStatusCode.TooManyRequests);
        Assert.NotNull(third.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task RequestsRejectedForAMissingKey_StillCount()
    {
        using var factory = Limited(permits: 50, writes: 2);
        var client = factory.CreateApiClient("198.51.100.3", withKey: false);
        var body = JsonContent.Create(new CreateCustomerDto { CompanyName = "x", GLN = ApiTestHelpers.NewGln() });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/customers", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/customers", body)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/api/customers", body)).StatusCode);
    }

    [Fact]
    public async Task HealthEndpoints_AreExempt()
    {
        using var factory = Limited(permits: 2, writes: 1);
        var client = factory.CreateApiClient("198.51.100.4");

        foreach (var path in new[] { "/health/live", "/health/ready", "/health", "/api/health" })
            Assert.All(await GetManyAsync(client, path, 8), c => Assert.Equal(HttpStatusCode.OK, c));

        // and they did not use up the client's own budget
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task EachClientAddressHasItsOwnBudget()
    {
        using var factory = Limited(permits: 3);
        var first = factory.CreateApiClient("198.51.100.5");
        var second = factory.CreateApiClient("198.51.100.6");

        await GetManyAsync(first, "/api/customers", 3);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await first.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task TheBudgetComesBackWhenTheWindowEnds()
    {
        using var factory = Limited(permits: 2, window: 1);
        var client = factory.CreateApiClient("198.51.100.7");

        await GetManyAsync(client, "/api/customers", 2);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/customers")).StatusCode);

        await Task.Delay(1300);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task OffByDefault_NothingIsLimited()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient("198.51.100.8");

        Assert.All(await GetManyAsync(client, "/api/customers", 400), c => Assert.Equal(HttpStatusCode.OK, c));
    }
}

public class ProxyHeaderTests
{
    private static ConfiguredApiFactory Behind(bool trust, string? header = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["RateLimit:Enabled"] = "true",
            ["RateLimit:PermitLimit"] = "3",
            ["RateLimit:WriteLimit"] = "50",
            ["Proxy:TrustForwardedHeaders"] = trust ? "true" : "false"
        };
        if (header is not null)
            settings["Proxy:ForwardedForHeader"] = header;
        return new ConfiguredApiFactory(settings);
    }

    private static async Task<HttpStatusCode> GetAsync(HttpClient client, string forwarded, string header = "X-Forwarded-For")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/customers");
        request.Headers.TryAddWithoutValidation(header, forwarded);
        return (await client.SendAsync(request)).StatusCode;
    }

    private static async Task<HttpStatusCode> GetBothAsync(HttpClient client, string cloudflare, string forwarded)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/customers");
        request.Headers.TryAddWithoutValidation("CF-Connecting-IP", cloudflare);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwarded);
        return (await client.SendAsync(request)).StatusCode;
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("172.18.0.1")] // Docker bridge gateway: what the container sees when cloudflared connects to the published port
    [InlineData("10.1.2.3")]
    [InlineData("192.168.1.13")]
    [InlineData("fd00::5")]
    public async Task TrustedPeer_ClientsBehindTheProxyGetSeparateBudgets(string proxyAddress)
    {
        using var factory = Behind(trust: true);
        var proxy = factory.CreateApiClient(proxyAddress);

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, "198.51.100.10"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(proxy, "198.51.100.10"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, "198.51.100.11"));
    }

    [Fact]
    public async Task TrustedPeer_AValueThePrependedByTheClientDoesNotChangeTheBucket()
    {
        using var factory = Behind(trust: true);
        var proxy = factory.CreateApiClient("127.0.0.1");

        // Cloudflare appends the connecting address to what the client sent: the rightmost entry is the real client
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, $"10.0.0.{i}, 198.51.100.12"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(proxy, "10.9.9.9, 198.51.100.12"));
    }

    [Fact]
    public async Task UntrustedPeer_TheHeaderIsIgnored_SoItCannotBeUsedToDodgeTheLimit()
    {
        using var factory = Behind(trust: true);
        var stranger = factory.CreateApiClient("203.0.113.50"); // a public address: not a proxy we trust

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, await GetAsync(stranger, $"198.51.100.{20 + i}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(stranger, "198.51.100.99"));
    }

    [Fact]
    public async Task TrustSwitchedOff_TheHeaderIsIgnoredEvenFromLoopback()
    {
        using var factory = Behind(trust: false);
        var local = factory.CreateApiClient("127.0.0.1");

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, await GetAsync(local, $"198.51.100.{30 + i}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(local, "198.51.100.99"));
    }

    [Fact]
    public async Task CloudflareHeader_CanBeSelected_AndTheStandardHeaderIsThenIgnored()
    {
        using var factory = Behind(trust: true, header: "CF-Connecting-IP");
        var proxy = factory.CreateApiClient("127.0.0.1");

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, "198.51.100.40", "CF-Connecting-IP"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(proxy, "198.51.100.40", "CF-Connecting-IP"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, "198.51.100.41", "CF-Connecting-IP"));

        // with the Cloudflare header selected, a forged X-Forwarded-For does not move the client into a fresh bucket
        Assert.Equal(HttpStatusCode.OK, await GetBothAsync(proxy, "198.51.100.42", "1.1.1.1"));
        Assert.Equal(HttpStatusCode.OK, await GetBothAsync(proxy, "198.51.100.42", "2.2.2.2"));
        Assert.Equal(HttpStatusCode.OK, await GetBothAsync(proxy, "198.51.100.42", "3.3.3.3"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetBothAsync(proxy, "198.51.100.42", "4.4.4.4"));
    }
}

public class ResourceLimitTests
{
    [Fact]
    public async Task NoLimits_KeepTheBuiltInMaximumOf10000()
    {
        using var db = new TestDb();
        var e = await Assert.ThrowsAsync<ArgumentException>(() => db.CreateWorkOrderAsync(10_001));
        Assert.Equal("Quantity must be at most 10000", e.Message);
    }

    [Fact]
    public async Task MaxQuantity_LowersTheCap_ButNeverRaisesItAboveTheBuiltInOne()
    {
        using var db = new TestDb();
        var limited = new WorkOrderService(db.Context, db.GS1, new WorkOrderLimits(MaxQuantity: 50));
        var request = new CreateWorkOrderDto { ProductId = TestDb.SeedProduct1Id, Quantity = 51, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1) };

        var e = await Assert.ThrowsAsync<ArgumentException>(() => limited.CreateAsync(request));
        Assert.Equal("Quantity must be at most 50", e.Message);
        request.Quantity = 50;
        await limited.CreateAsync(request);

        var generous = new WorkOrderService(db.Context, db.GS1, new WorkOrderLimits(MaxQuantity: 50_000));
        request.Quantity = 10_001;
        e = await Assert.ThrowsAsync<ArgumentException>(() => generous.CreateAsync(request));
        Assert.Equal("Quantity must be at most 10000", e.Message);
    }

    [Fact]
    public async Task MaxLiveWorkOrders_CountsOnlyWorkOrdersThatAreNotDeleted()
    {
        using var db = new TestDb(); // starts with one live work order (model seed)
        var limited = new WorkOrderService(db.Context, db.GS1, new WorkOrderLimits(MaxLiveWorkOrders: 3));
        CreateWorkOrderDto Request(int start) => new()
        {
            ProductId = TestDb.SeedProduct1Id, Quantity = 1, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1), SerialStart = start
        };

        var first = await limited.CreateAsync(Request(1));
        await limited.CreateAsync(Request(2));
        var e = await Assert.ThrowsAsync<ArgumentException>(() => limited.CreateAsync(Request(3)));
        Assert.Contains("limit of 3 work orders", e.Message);

        Assert.True(await limited.DeleteAsync(first.Id));
        await limited.CreateAsync(Request(3)); // room again
    }

    [Fact]
    public async Task MaxStoredSerialNumbers_CountsDeletedOnesToo_SoCreateDeleteLoopsAreBounded()
    {
        using var db = new TestDb();
        var limited = new WorkOrderService(db.Context, db.GS1, new WorkOrderLimits(MaxStoredSerialNumbers: 25));
        CreateWorkOrderDto Request(int start) => new()
        {
            ProductId = TestDb.SeedProduct1Id, Quantity = 10, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1), SerialStart = start
        };

        var first = await limited.CreateAsync(Request(1));
        Assert.True(await limited.DeleteAsync(first.Id));
        var second = await limited.CreateAsync(Request(100));
        Assert.True(await limited.DeleteAsync(second.Id));

        // nothing is live any more, but 20 serials are still stored: 10 more would pass 25
        var e = await Assert.ThrowsAsync<ArgumentException>(() => limited.CreateAsync(Request(200)));
        Assert.Contains("storage limit of 25", e.Message);
        Assert.Equal(20, await db.Context.SerialNumbers.IgnoreQueryFilters().CountAsync());
        await limited.CreateAsync(new CreateWorkOrderDto
        {
            ProductId = TestDb.SeedProduct1Id, Quantity = 5, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1), SerialStart = 300
        });
    }

    [Fact]
    public async Task ConfiguredLimits_AnswerBadRequestWithAClearMessage()
    {
        using var factory = new ConfiguredApiFactory(new()
        {
            ["Limits:MaxWorkOrderQuantity"] = "20",
            ["Limits:MaxLiveWorkOrders"] = "3" // the model seed work order is one of them
        });
        var client = factory.CreateApiClient();
        var customer = await ApiTestHelpers.CreateCustomerAsync(client);
        var product = await ApiTestHelpers.CreateProductAsync(client, customer.Id);

        var tooMany = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = product.Id, Quantity = 21, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1)
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("Quantity must be at most 20", await tooMany.Content.ReadAsStringAsync());

        await ApiTestHelpers.CreateWorkOrderAsync(client, product.Id, quantity: 20, serialStart: 1);
        await ApiTestHelpers.CreateWorkOrderAsync(client, product.Id, quantity: 20, serialStart: 100);
        var full = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = product.Id, Quantity = 1, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1), SerialStart = 500
        });
        Assert.Equal(HttpStatusCode.BadRequest, full.StatusCode);
        Assert.Contains("limit of 3 work orders", await full.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ConcurrentCreates_NeverExceedTheLiveWorkOrderCapOnSqlite()
    {
        using var factory = new ConfiguredApiFactory(new() { ["Limits:MaxLiveWorkOrders"] = "6" });
        var client = factory.CreateApiClient();
        var customer = await ApiTestHelpers.CreateCustomerAsync(client);
        var product = await ApiTestHelpers.CreateProductAsync(client, customer.Id);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
            {
                ProductId = product.Id, Quantity = 1, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1), SerialStart = i + 1
            }))));

        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Created)); // 6 minus the model seed work order
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        var live = await client.GetFromJsonAsync<List<WorkOrderDto>>("/api/workorders");
        Assert.Equal(6, live!.Count);
    }
}

public class LandingPageTests
{
    [Fact]
    public async Task Root_RedirectsToSwaggerUi_WithoutAKey()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient(withKey: false);

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/swagger", response.Headers.Location?.OriginalString);
        var swagger = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
    }

    [Fact]
    public async Task Root_IsNotPartOfTheApiDocument()
    {
        using var factory = new ConfiguredApiFactory();
        var json = await factory.CreateApiClient(withKey: false).GetStringAsync("/swagger/v1/swagger.json");
        Assert.False(JsonDocument.Parse(json).RootElement.GetProperty("paths").TryGetProperty("/", out _));
    }
}

public class RequestRejectedExceptionHandlerTests
{
    private static async Task<(DefaultHttpContext Context, bool Handled)> RunAsync(Exception exception)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var handled = await new RequestRejectedExceptionHandler().TryHandleAsync(context, exception, CancellationToken.None);
        return (context, handled);
    }

    [Fact]
    public async Task OversizedBody_Answers413ProblemJson()
    {
        var (context, handled) = await RunAsync(new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));

        Assert.True(handled);
        Assert.Equal(413, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        var body = JsonDocument.Parse(context.Response.Body).RootElement;
        Assert.Equal("Payload Too Large", body.GetProperty("title").GetString());
        Assert.Equal(413, body.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task OtherRejectedRequests_KeepKestrelsStatus()
    {
        var (context, handled) = await RunAsync(new BadHttpRequestException("Malformed.", StatusCodes.Status400BadRequest));

        Assert.True(handled);
        Assert.Equal(400, context.Response.StatusCode);
    }

    [Fact]
    public async Task OtherExceptions_AreLeftToTheNextHandler()
    {
        var (_, handled) = await RunAsync(new InvalidOperationException());
        Assert.False(handled);
    }

    [Fact]
    public async Task BusyDatabase_Answers503WithRetryAfter_OtherExceptionsAreIgnored()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var handler = new DatabaseBusyExceptionHandler();

        Assert.False(await handler.TryHandleAsync(context, new InvalidOperationException(), CancellationToken.None));
        Assert.True(await handler.TryHandleAsync(context, new DbUpdateException("x", new Microsoft.Data.Sqlite.SqliteException("locked", 5)), CancellationToken.None));
        Assert.Equal(503, context.Response.StatusCode);
        Assert.Equal("1", context.Response.Headers.RetryAfter.ToString());
    }
}
