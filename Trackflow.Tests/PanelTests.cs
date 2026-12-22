using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Trackflow.Tests;

/// <summary>
/// The Blazor WebAssembly panel (Trackflow.Web) is served by the API application: the HTML shell at the root and at the
/// panel's client-side routes, the runtime files, with no API key and outside the rate limiter. Everything the API owns
/// (<c>/api</c>, <c>/swagger</c>, <c>/health</c>) behaves as before.
/// </summary>
public class PanelTests
{
    private static readonly string AWorkOrderRoute = "/work-orders/" + Guid.NewGuid() + "?node=" + Guid.NewGuid();

    [Theory]
    [InlineData("/")]
    [InlineData("/work-orders")]
    [InlineData("/trace")]
    [InlineData("/products")]
    [InlineData("/customers")]
    public async Task Root_and_client_routes_serve_the_html_shell(string path)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        await AssertShellAsync(await client.GetAsync(path));
    }

    [Theory]
    [InlineData("/work-orders/{0}?node={0}")]
    [InlineData("/products/{0}")]
    [InlineData("/customers/{0}")]
    [InlineData("/trace?code=%281%29%2801%29")]
    public async Task Nested_and_query_routes_serve_the_shell_not_a_404(string route)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        await AssertShellAsync(await client.GetAsync(string.Format(route, Guid.NewGuid())));
    }

    [Fact]
    public async Task A_work_order_detail_route_serves_the_shell_not_a_404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        await AssertShellAsync(await client.GetAsync(AWorkOrderRoute));
    }

    [Fact]
    public async Task The_shell_loads_the_runtime_and_the_stylesheet_from_files_that_exist()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/");

        Assert.Contains("<title>Trackflow</title>", html);
        Assert.Contains("GS1 serialization and aggregation simulation", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/_framework/blazor.webassembly.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/app.css")).StatusCode);
    }

    [Theory]
    [InlineData("/api/nope")]
    [InlineData("/api/workorders/not-a-guid")]
    [InlineData("/api")]
    public async Task Unknown_api_addresses_stay_a_404_problem_and_never_the_shell(string path)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_missing_static_file_is_a_404_and_not_the_shell()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/no-such-file.js");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Only_reads_get_the_shell()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/work-orders", new StringContent(""));

        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Swagger_and_health_are_not_taken_over_by_the_panel()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var swagger = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        Assert.Contains("swagger-ui", await swagger.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode);
        Assert.Equal("application/json", (await client.GetAsync("/health/live")).Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/work-orders")]
    [InlineData("/trace")]
    [InlineData("/products")]
    [InlineData("/customers")]
    [InlineData("/css/app.css")]
    [InlineData("/_framework/blazor.webassembly.js")]
    public async Task The_panel_needs_no_api_key_when_one_is_configured(string path)
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient(withKey: false);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        // ... while the API keeps its own rule: a write without the key is refused
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/workorders/" + Guid.NewGuid() + "/reset", null)).StatusCode);
    }

    [Fact]
    public async Task Panel_files_are_not_counted_by_the_rate_limiter()
    {
        using var factory = new ConfiguredApiFactory(new()
        {
            ["RateLimit:Enabled"] = "true",
            ["RateLimit:PermitLimit"] = "3",
            ["RateLimit:WriteLimit"] = "3",
            ["RateLimit:WindowSeconds"] = "60"
        });
        var client = factory.CreateApiClient(remoteIp: "203.0.113.50", withKey: false);

        for (var i = 0; i < 12; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/app.css")).StatusCode);

        // the API calls the page makes next still have their whole budget
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/meta")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/meta")).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/work-orders")]
    [InlineData("/js/panel.js")]
    [InlineData("/css/app.css")]
    [InlineData("/Trackflow.Web.styles.css")]
    public async Task Files_without_a_content_hash_must_be_revalidated_and_a_conditional_request_answers_304(string path)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        var etag = response.Headers.ETag;
        Assert.NotNull(etag);

        using var conditional = new HttpRequestMessage(HttpMethod.Get, path);
        conditional.Headers.IfNoneMatch.Add(etag);
        var revalidated = await client.SendAsync(conditional);

        Assert.Equal(HttpStatusCode.NotModified, revalidated.StatusCode);
        Assert.Equal("no-cache", revalidated.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task An_api_response_gets_no_cache_header_from_the_panel_hosting()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/meta");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.CacheControl);
    }

    private static async Task AssertShellAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<div id=\"app\">", await response.Content.ReadAsStringAsync());
    }
}
