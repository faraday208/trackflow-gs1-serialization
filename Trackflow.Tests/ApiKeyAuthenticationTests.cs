using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Trackflow.API.Authentication;

namespace Trackflow.Tests;

public class ApiKeyAuthenticationTests
{
    private const string Header = "X-Api-Key";

    // Generated per run: the tests never contain a key that could be mistaken for a real one
    private static readonly string Key = "test-" + Guid.NewGuid().ToString("N");

    private static async Task<StringContent> NewCustomerBodyAsync(HttpClient client)
    {
        // generate-gln is a GET and therefore open; the POST below is the protected write
        var gln = (await client.GetFromJsonAsync<JsonElement>("/api/customers/generate-gln")).GetProperty("gln").GetString();
        return JsonContent("{\"companyName\":\"Auth Test\",\"gln\":\"" + gln + "\"}");
    }

    private static StringContent JsonContent(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    private static async Task<HttpResponseMessage> CreateCustomerAsync(HttpClient client, params string[] keys)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/customers") { Content = await NewCustomerBodyAsync(client) };
        if (keys.Length > 0)
            request.Headers.Add(Header, keys);
        return await client.SendAsync(request);
    }

    private static async Task AssertUnauthorizedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "ApiKey");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(401, JsonDocument.Parse(body).RootElement.GetProperty("status").GetInt32());
        Assert.DoesNotContain(Key, body);
    }

    [Fact]
    public async Task Write_without_key_is_401_problem_json_with_challenge()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client));
    }

    [Fact]
    public async Task Write_with_wrong_key_is_401_and_creates_nothing()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();

        await AssertUnauthorizedAsync(await CreateCustomerAsync(client, Key + "x"));

        var customers = await client.GetFromJsonAsync<JsonElement>("/api/customers");
        Assert.Equal(1, customers.GetArrayLength()); // the seeded demo customer only
    }

    [Fact]
    public async Task Missing_and_wrong_key_give_the_same_answer()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();

        var missing = await (await CreateCustomerAsync(client)).Content.ReadAsStringAsync();
        var wrong = await (await CreateCustomerAsync(client, "nope")).Content.ReadAsStringAsync();
        Assert.Equal(missing, wrong);
    }

    [Fact]
    public async Task Write_with_correct_key_succeeds()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await CreateCustomerAsync(client, Key)).StatusCode);
    }

    [Fact]
    public async Task Header_name_is_case_insensitive()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/customers") { Content = await NewCustomerBodyAsync(client) };
        request.Headers.Add("x-api-key", Key);
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Empty_key_header_is_401(string value)
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client, value));
    }

    [Fact]
    public async Task Repeated_key_header_is_401_even_if_one_value_is_correct()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client, Key, Key));
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client, "other", Key));
    }

    [Fact]
    public async Task Key_of_different_length_is_401()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client, Key[..^1]));
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client, Key + Key));
    }

    [Theory]
    [InlineData("/api/customers")]
    [InlineData("/api/products")]
    [InlineData("/api/workorders")]
    [InlineData("/api/customers/generate-gln")]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/swagger/v1/swagger.json")]
    public async Task Read_endpoints_stay_open_when_a_key_is_configured(string path)
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Gs1_parse_stays_open_when_a_key_is_configured()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/api/gs1/parse",
            JsonContent("{\"data\":\"(01)04006381333931(21)0000000001\"}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_document_declares_the_scheme_and_marks_only_write_operations()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();
        var doc = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var scheme = doc.GetProperty("components").GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal(Header, scheme.GetProperty("name").GetString());

        var paths = doc.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/Customers").GetProperty("post").TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/api/Customers").GetProperty("get").TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/api/gs1/parse").GetProperty("post").TryGetProperty("security", out _));
    }

    [Fact]
    public async Task Without_a_key_in_Development_everything_is_open()
    {
        using var factory = new ApiFactory(apiKey: null, "Development");
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await CreateCustomerAsync(client)).StatusCode);
    }

    [Fact]
    public async Task A_configured_key_is_enforced_in_Development_too()
    {
        using var factory = new ApiFactory(Key, "Development");
        using var client = factory.CreateClient();
        await AssertUnauthorizedAsync(await CreateCustomerAsync(client));
        Assert.Equal(HttpStatusCode.Created, (await CreateCustomerAsync(client, Key)).StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Without_a_key_outside_Development_startup_fails_with_a_clear_message(string environment)
    {
        using var factory = new ApiFactory(apiKey: null, environment);
        var ex = Record.Exception(() => factory.CreateClient());
        Assert.NotNull(ex);
        Assert.Contains("Auth:ApiKey is not configured", Flatten(ex));
    }

    [Fact]
    public void A_blank_key_counts_as_not_configured()
    {
        using var factory = new ApiFactory("   ", "Production");
        var ex = Record.Exception(() => factory.CreateClient());
        Assert.Contains("Auth:ApiKey is not configured", Flatten(ex));
    }

    private static string Flatten(Exception? ex)
    {
        var text = new System.Text.StringBuilder();
        for (; ex is not null; ex = ex.InnerException)
            text.AppendLine(ex.Message);
        return text.ToString();
    }

    // --- Guard: a future write endpoint must not ship unprotected by accident ---

    /// <summary>Write-method endpoints that are open on purpose. Adding one here is a conscious decision.</summary>
    /// <remarks>The two sign-in endpoints are open because a visitor has no session before signing in (OperatorSignInTests covers them).</remarks>
    private static readonly HashSet<string> AllowedAnonymousWrites = new() { "POST api/gs1/parse", "POST api/auth/login", "POST api/auth/logout" };

    private static bool IsSafe(string method) => method is "GET" or "HEAD" or "OPTIONS";

    private static List<(string Method, string Pattern, bool Anonymous)> Endpoints(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>() is not null)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["(any)"])
                .Select(m => (m, e.RoutePattern.RawText ?? "", e.Metadata.GetMetadata<IAllowAnonymous>() is not null)))
            .ToList();

    [Fact]
    public async Task The_fallback_policy_is_registered()
    {
        using var factory = new ApiFactory(Key, "Production");
        _ = factory.CreateClient();
        var provider = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        Assert.NotNull(await provider.GetFallbackPolicyAsync());
    }

    [Fact]
    public void Every_non_GET_action_is_protected_unless_explicitly_allow_listed()
    {
        using var factory = new ApiFactory(Key, "Production");
        _ = factory.CreateClient();
        var endpoints = Endpoints(factory.Services);
        Assert.True(endpoints.Count > 30, "controller actions were not discovered");

        var openWrites = endpoints
            .Where(e => !IsSafe(e.Method) && e.Anonymous)
            .Select(e => $"{e.Method} {e.Pattern}")
            .ToHashSet();
        Assert.Equal(AllowedAnonymousWrites, openWrites);
    }

    [Fact]
    public async Task Every_write_endpoint_answers_401_without_a_key()
    {
        using var factory = new ApiFactory(Key, "Production");
        using var client = factory.CreateClient();

        var writes = Endpoints(factory.Services)
            .Where(e => !IsSafe(e.Method) && !AllowedAnonymousWrites.Contains($"{e.Method} {e.Pattern}"))
            .ToList();
        Assert.True(writes.Count >= 20, "write endpoints were not discovered");

        foreach (var (method, pattern, _) in writes)
        {
            var path = "/" + System.Text.RegularExpressions.Regex.Replace(pattern, @"\{[^}]+\}", m =>
                m.Value.Contains(":int") ? "1" : Guid.Empty.ToString());
            var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
            {
                Content = JsonContent("{}")
            });
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} answered {(int)response.StatusCode}");
        }
    }

    // --- Units ---

    [Theory]
    [InlineData("secret", "secret", true)]
    [InlineData("secret", "Secret", false)]
    [InlineData("secret", "secre", false)]
    [InlineData("secret", "secrets", false)]
    [InlineData("secret", "", false)]
    [InlineData("secret", null, false)]
    [InlineData("kl\u00fc\u00e7", "kl\u00fc\u00e7", true)]
    public void Comparer_matches_only_identical_keys(string expected, string? supplied, bool match) =>
        Assert.Equal(match, ApiKeyComparer.Matches(expected, supplied));

    [Theory]
    [InlineData("Production", null, false)]
    [InlineData("Production", "  ", false)]
    [InlineData("Production", "k", true)]
    [InlineData("Development", null, true)]
    [InlineData("Development", "k", true)]
    public void Options_validator_fails_closed_outside_Development(string environment, string? key, bool valid)
    {
        var env = new FakeEnvironment(environment);
        var result = new ApiKeyOptionsValidator(env).Validate(null, new ApiKeyOptions { ApiKey = key });
        Assert.Equal(valid, result.Succeeded);
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
