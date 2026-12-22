using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>Setup shared by the demo operator tests: a demo deployment with the published demo account.</summary>
internal static class OperatorFixture
{
    public const string Email = "operator@trackflow.example";
    public const string Password = "demo-pass-for-tests";
    public const string PanelHeader = "X-Trackflow-Panel";
    private static int _serial = 700_000;

    public static ConfiguredApiFactory Factory(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Demo:Enabled"] = "true",
            ["Demo:Operator:Email"] = Email,
            ["Demo:Operator:Password"] = Password
        };
        foreach (var (key, value) in extra ?? new())
            settings[key] = value;
        return new ConfiguredApiFactory(settings);
    }

    /// <summary>A client without the API key; it keeps cookies. <paramref name="panel"/> adds the panel header to every request.</summary>
    public static HttpClient Client(ConfiguredApiFactory factory, bool panel = true, string? remoteIp = null)
    {
        var client = factory.CreateApiClient(remoteIp, withKey: false);
        if (panel)
            client.DefaultRequestHeaders.Add(PanelHeader, "1");
        return client;
    }

    public static Task<HttpResponseMessage> LoginAsync(HttpClient client, string? email = Email, string? password = Password)
    {
        // The header is on the request itself, so that a client without the default header can sign in as well
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new LoginDto { Email = email, Password = password }) };
        if (!client.DefaultRequestHeaders.Contains(PanelHeader))
            request.Headers.Add(PanelHeader, "1");
        return client.SendAsync(request);
    }

    public static async Task<HttpClient> SignedInAsync(ConfiguredApiFactory factory, string? remoteIp = null, bool panel = true)
    {
        var client = Client(factory, panel, remoteIp);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(client)).StatusCode);
        return client;
    }

    public static async Task<Guid> SeededProductAsync(HttpClient client) =>
        (await client.GetJsonAsync<List<ProductDto>>("/api/products"))![0].Id;

    public static async Task<WorkOrderDto> CreateOrderAsync(HttpClient client, int quantity = 6)
    {
        var productId = await SeededProductAsync(client);
        return await CreateWorkOrderAsync(client, productId, quantity, serialStart: Interlocked.Add(ref _serial, 1000), lot: "OP-" + quantity);
    }

    public static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
}

public class OperatorLoginTests
{
    [Fact]
    public async Task Login_with_the_demo_account_answers_204_and_sets_a_hardened_session_cookie()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        var response = await OperatorFixture.LoginAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("trackflow.session=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        // Plain http (local development): SameAsRequest leaves Secure off; it is not a persistent cookie either
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires", cookie, StringComparison.OrdinalIgnoreCase);
        // The value is an opaque key, not the account
        Assert.DoesNotContain("operator", cookie.Split(';')[0], StringComparison.OrdinalIgnoreCase);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task The_session_cookie_is_marked_Secure_when_the_request_came_over_https()
    {
        using var factory = OperatorFixture.Factory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(OperatorFixture.PanelHeader, "1");

        var response = await OperatorFixture.LoginAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("secure", response.Headers.GetValues("Set-Cookie").Single(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(" OPERATOR@Trackflow.Example ")]
    [InlineData("operator@trackflow.example")]
    public async Task The_email_is_compared_trimmed_and_without_regard_to_case(string typed)
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        Assert.Equal(HttpStatusCode.NoContent, (await OperatorFixture.LoginAsync(client, typed)).StatusCode);
        var session = await client.GetJsonAsync<SessionDto>("/api/auth/session");
        Assert.Equal(OperatorFixture.Email, session!.Email); // the account as configured, not as typed
    }

    [Theory]
    [InlineData("operator@trackflow.example", "wrong")]
    [InlineData("someone@else.example", OperatorFixture.Password)]
    [InlineData("operator@trackflow.example", "demo-pass-for-tests ")] // the password is compared exactly
    [InlineData("operator@trackflow.example", "")]
    [InlineData("", OperatorFixture.Password)]
    [InlineData(null, null)]
    public async Task Wrong_credentials_answer_401_with_one_generic_message_and_no_cookie(string? email, string? password)
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        var response = await OperatorFixture.LoginAsync(client, email, password);

        var detail = await ProblemDetailAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal("The email or password is not correct.", detail);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.False((await client.GetJsonAsync<SessionDto>("/api/auth/session"))!.SignedIn);
    }

    [Fact]
    public async Task A_malformed_login_body_is_a_400_problem()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        var response = await client.PostAsync("/api/auth/login", OperatorFixture.Json("{not json"));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Login_and_logout_need_the_panel_header_and_a_wrong_header_value_does_not_count()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory, panel: false);

        var detail = await ProblemDetailAsync(await client.PostAsJsonAsync("/api/auth/login", new LoginDto { Email = OperatorFixture.Email, Password = OperatorFixture.Password }), HttpStatusCode.Forbidden);
        Assert.Contains("X-Trackflow-Panel", detail);
        await AssertProblemAsync(await client.PostAsync("/api/auth/logout", null), HttpStatusCode.Forbidden);

        client.DefaultRequestHeaders.Add(OperatorFixture.PanelHeader, "yes");
        await AssertProblemAsync(await OperatorFixture.LoginAsync(client), HttpStatusCode.Forbidden);
        Assert.False((await client.GetJsonAsync<SessionDto>("/api/auth/session"))!.SignedIn);
    }

    [Fact]
    public async Task A_repeated_panel_header_does_not_count()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory, panel: false);
        client.DefaultRequestHeaders.Add(OperatorFixture.PanelHeader, ["1", "1"]);

        await AssertProblemAsync(await OperatorFixture.LoginAsync(client), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Session_reports_nobody_then_the_operator_then_nobody_after_logout()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        var anonymous = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        var none = await anonymous.ReadAsync<SessionDto>();
        Assert.False(none.SignedIn);
        Assert.Null(none.Email);
        Assert.Null(none.Role);

        await OperatorFixture.LoginAsync(client);
        var session = await client.GetJsonAsync<SessionDto>("/api/auth/session");
        Assert.True(session!.SignedIn);
        Assert.Equal(OperatorFixture.Email, session.Email);
        Assert.Equal("operator", session.Role);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.False((await client.GetJsonAsync<SessionDto>("/api/auth/session"))!.SignedIn);
    }

    [Fact]
    public async Task Logout_without_a_session_is_still_204()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session_on_the_server_so_a_copied_cookie_stops_working()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);
        var login = await OperatorFixture.LoginAsync(client);
        var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        // The copy works while the session lives
        using var copy = factory.CreateClient(new() { HandleCookies = false, AllowAutoRedirect = false });
        using var before = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        before.Headers.Add("Cookie", cookie);
        Assert.True((await (await copy.SendAsync(before)).ReadAsync<SessionDto>()).SignedIn);

        await client.PostAsync("/api/auth/logout", null);

        using var after = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        after.Headers.Add("Cookie", cookie);
        Assert.False((await (await copy.SendAsync(after)).ReadAsync<SessionDto>()).SignedIn);
        using var write = new HttpRequestMessage(HttpMethod.Post, "/api/workorders") { Content = OperatorFixture.Json("{}") };
        write.Headers.Add("Cookie", cookie);
        write.Headers.Add(OperatorFixture.PanelHeader, "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.SendAsync(write)).StatusCode);
    }

    [Fact]
    public async Task A_session_ends_eight_hours_after_sign_in_whatever_the_visitor_does()
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);

        factory.Time.Advance(TimeSpan.FromHours(7) + TimeSpan.FromMinutes(50));
        Assert.True((await client.GetJsonAsync<SessionDto>("/api/auth/session"))!.SignedIn); // no sliding: activity does not extend it

        factory.Time.Advance(TimeSpan.FromMinutes(20));
        Assert.False((await client.GetJsonAsync<SessionDto>("/api/auth/session"))!.SignedIn);
        await AssertProblemAsync(await client.PostAsync("/api/workorders", OperatorFixture.Json("{}")), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_garbage_cookie_is_just_an_anonymous_request()
    {
        using var factory = OperatorFixture.Factory();
        using var client = factory.CreateClient(new() { HandleCookies = false, AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/workorders") { Content = OperatorFixture.Json("{}") };
        request.Headers.Add("Cookie", "trackflow.session=CfDJ8-not-a-real-session");
        request.Headers.Add(OperatorFixture.PanelHeader, "1");

        await AssertProblemAsync(await client.SendAsync(request), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Meta_offers_the_published_account_when_sign_in_is_on()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);

        var meta = await client.GetJsonAsync<MetaDto>("/api/meta");

        Assert.True(meta!.WriteProtected); // unchanged: writes still need the key or a session
        Assert.True(meta.SignIn.Available);
        Assert.Equal(OperatorFixture.Email, meta.SignIn.Email);
        Assert.Equal(OperatorFixture.Password, meta.SignIn.Password);
    }

    public static IEnumerable<object[]> UnavailableSettings() =>
    [
        [new Dictionary<string, string?> { ["Demo:Enabled"] = "false", ["Demo:Operator:Email"] = OperatorFixture.Email, ["Demo:Operator:Password"] = OperatorFixture.Password }],
        [new Dictionary<string, string?> { ["Demo:Enabled"] = "true" }],
        [new Dictionary<string, string?> { ["Demo:Enabled"] = "true", ["Demo:Operator:Email"] = OperatorFixture.Email }],
        [new Dictionary<string, string?> { ["Demo:Enabled"] = "true", ["Demo:Operator:Password"] = OperatorFixture.Password }],
        [new Dictionary<string, string?> { ["Demo:Enabled"] = "true", ["Demo:Operator:Email"] = "  ", ["Demo:Operator:Password"] = OperatorFixture.Password }],
        [new Dictionary<string, string?>
            { ["Demo:Operator:Email"] = OperatorFixture.Email, ["Demo:Operator:Password"] = OperatorFixture.Password }] // demo mode off by default
    ];

    [Theory]
    [MemberData(nameof(UnavailableSettings))]
    public async Task Without_demo_mode_and_both_values_the_auth_endpoints_are_404_and_meta_says_so(Dictionary<string, string?> settings)
    {
        using var factory = new ConfiguredApiFactory(settings);
        using var client = OperatorFixture.Client(factory);

        await AssertProblemAsync(await OperatorFixture.LoginAsync(client), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.PostAsync("/api/auth/logout", null), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.GetAsync("/api/auth/session"), HttpStatusCode.NotFound);

        var meta = await client.GetJsonAsync<MetaDto>("/api/meta");
        Assert.False(meta!.SignIn.Available);
        Assert.Null(meta.SignIn.Email);
        Assert.Null(meta.SignIn.Password);
    }

    [Fact]
    public async Task Without_sign_in_the_404_comes_before_the_panel_header_check_and_the_workflow_stays_key_only()
    {
        using var factory = new ConfiguredApiFactory();
        using var client = OperatorFixture.Client(factory, panel: false);

        await AssertProblemAsync(await OperatorFixture.LoginAsync(client), HttpStatusCode.NotFound);
        var denied = await client.PostAsync("/api/workorders", OperatorFixture.Json("{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains(denied.Headers.WwwAuthenticate, h => h.Scheme == "ApiKey");

        using var keyed = factory.CreateApiClient();
        var order = await CreateOrderThroughKeyAsync(keyed);
        Assert.Equal(WorkOrderStatus.Created, order.Status);
    }

    private static async Task<WorkOrderDto> CreateOrderThroughKeyAsync(HttpClient keyed) => await OperatorFixture.CreateOrderAsync(keyed);
}

public class OperatorAuthorizationTests
{
    private static readonly Guid Unknown = Guid.Parse("99999999-9999-9999-9999-999999999999");

    /// <summary>Every write that is not part of the line workflow: a signed-in operator must be refused, the key must pass.</summary>
    public static IEnumerable<object?[]> KeyOnlyWrites() =>
    [
        ["DELETE", "/api/workorders/{wo}", null],
        ["POST", "/api/workorders/{wo}/reset", null],
        ["PUT", "/api/workorders/{wo}/status", "\"Cancelled\""],
        ["POST", "/api/customers", "{\"companyName\":\"X\",\"gln\":\"0000000000000\"}"],
        ["PUT", "/api/customers/{customer}", "{\"companyName\":\"X\"}"],
        ["DELETE", "/api/customers/{customer}", null],
        ["POST", "/api/products", "{\"name\":\"X\"}"],
        ["PUT", "/api/products/{product}", "{\"name\":\"X\"}"],
        ["DELETE", "/api/products/{product}", null],
        ["POST", "/api/plc/{wo}/start", null],
        ["POST", "/api/plc/{wo}/stop", null],
        ["POST", "/api/plc/pallet/{wo}/complete", null]
    ];

    /// <summary>The line workflow: create, print (all, a count), verify (all, one, retry), aggregate and pack (box, pallet).</summary>
    public static IEnumerable<object?[]> OperatorWrites() =>
    [
        ["POST", "/api/workorders", "{}"],
        ["POST", "/api/serialization/{wo}/print", null],
        ["POST", "/api/serialization/{wo}/print/1", null],
        ["POST", "/api/serialization/{wo}/verify", null],
        ["POST", "/api/serialization/{wo}/verify-single", null],
        ["POST", "/api/serialization/{wo}/retry-verify", null],
        ["POST", "/api/workorders/{wo}/aggregate", null],
        ["POST", "/api/workorders/{wo}/boxes", "[]"],
        ["POST", "/api/workorders/{wo}/pallets", "[]"]
    ];

    /// <summary>
    /// Fills in the placeholders. Requests that must be refused only need an existing order (the smallest seeded one,
    /// read without a write); requests that run need a tiny order of their own, because a seeded order holds hundreds
    /// of serials and printing it takes seconds.
    /// </summary>
    private static async Task<string> ResolveAsync(HttpClient reader, string template, bool runs = false)
    {
        var order = runs
            ? await OperatorFixture.CreateOrderAsync(reader, 3)
            : (await reader.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!.MinBy(w => w.Quantity)!;
        var product = (await reader.GetJsonAsync<List<ProductDto>>("/api/products"))![0];
        return template.Replace("{wo}", order.Id.ToString()).Replace("{customer}", product.CustomerId.ToString()).Replace("{product}", product.Id.ToString());
    }

    private static HttpRequestMessage Build(string method, string url, string? body, bool panel)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
            request.Content = OperatorFixture.Json(body);
        if (panel)
            request.Headers.Add(OperatorFixture.PanelHeader, "1");
        return request;
    }

    [Theory]
    [MemberData(nameof(KeyOnlyWrites))]
    public async Task A_signed_in_operator_is_refused_with_403_problem_json_on_every_key_only_write(string method, string template, string? body)
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);
        var url = await ResolveAsync(client, template);

        var response = await client.SendAsync(Build(method, url, body, panel: true));

        var detail = await ProblemDetailAsync(response, HttpStatusCode.Forbidden);
        Assert.Contains("API key", detail);
        Assert.False(response.Headers.WwwAuthenticate.Any());
    }

    [Theory]
    [MemberData(nameof(KeyOnlyWrites))]
    public async Task The_key_alone_still_passes_the_key_only_writes_without_a_panel_header(string method, string template, string? body)
    {
        using var factory = OperatorFixture.Factory();
        using var client = factory.CreateApiClient();
        var url = await ResolveAsync(client, template, runs: true);

        var response = await client.SendAsync(Build(method, url, body, panel: false));

        // Authorized: whatever the action answers (204, 400, 404, 409), it is not 401 or 403
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(OperatorWrites))]
    public async Task A_signed_in_operator_is_authorized_for_the_workflow_steps(string method, string template, string? body)
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);
        var url = await ResolveAsync(client, template, runs: true);

        var response = await client.SendAsync(Build(method, url, body, panel: true));

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(OperatorWrites))]
    public async Task The_key_passes_the_workflow_steps_with_or_without_the_panel_header(string method, string template, string? body)
    {
        using var factory = OperatorFixture.Factory();
        using var client = factory.CreateApiClient();
        var url = await ResolveAsync(client, template, runs: true);

        foreach (var panel in new[] { false, true })
        {
            var response = await client.SendAsync(Build(method, url, body, panel));
            Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Theory]
    [MemberData(nameof(OperatorWrites))]
    public async Task Without_key_or_session_the_workflow_steps_are_401_problem_json(string method, string template, string? body)
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);
        var url = await ResolveAsync(client, template);

        var response = await client.SendAsync(Build(method, url, body, panel: true));

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "ApiKey");
    }

    [Theory]
    [MemberData(nameof(OperatorWrites))]
    public async Task A_session_request_without_the_panel_header_is_403_and_changes_nothing(string method, string template, string? body)
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory, panel: false);
        var url = await ResolveAsync(client, template);
        var before = (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!.Count;

        var response = await client.SendAsync(Build(method, url, body, panel: false));

        var detail = await ProblemDetailAsync(response, HttpStatusCode.Forbidden);
        Assert.Contains("X-Trackflow-Panel", detail);
        Assert.Equal(before, (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!.Count);
    }

    [Fact]
    public async Task A_session_request_with_a_wrong_panel_header_value_is_403()
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/workorders") { Content = OperatorFixture.Json("{}") };
        request.Headers.Add(OperatorFixture.PanelHeader, "0");
        await AssertProblemAsync(await client.SendAsync(request), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Reads_stay_anonymous_and_open_with_and_without_a_session()
    {
        using var factory = OperatorFixture.Factory();
        using var anonymous = OperatorFixture.Client(factory, panel: false);
        using var signedIn = await OperatorFixture.SignedInAsync(factory);

        foreach (var client in new[] { anonymous, signedIn })
            foreach (var path in new[] { "/api/workorders", "/api/products", "/api/customers", "/api/stats", "/api/meta", "/health/ready" })
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task The_key_works_next_to_a_session_and_a_wrong_key_does_not_hide_a_good_session()
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);
        var order = await OperatorFixture.CreateOrderAsync(client, 3); // a tiny order: the first seeded one holds hundreds of serials

        // Both credentials: the key is enough for a key-only write
        using var withKey = new HttpRequestMessage(HttpMethod.Post, $"/api/workorders/{order.Id}/reset");
        withKey.Headers.Add("X-Api-Key", ConfiguredApiFactory.ApiKey);
        withKey.Headers.Add(OperatorFixture.PanelHeader, "1");
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(withKey)).StatusCode);

        // A wrong key next to a good session: the session is what authorizes an operator step
        using var wrongKey = new HttpRequestMessage(HttpMethod.Post, $"/api/serialization/{order.Id}/print");
        wrongKey.Headers.Add("X-Api-Key", "nope");
        wrongKey.Headers.Add(OperatorFixture.PanelHeader, "1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(wrongKey)).StatusCode);

        // ... and does nothing for a key-only action (the session is not a key)
        using var keyOnly = new HttpRequestMessage(HttpMethod.Delete, $"/api/workorders/{order.Id}");
        keyOnly.Headers.Add("X-Api-Key", "nope");
        keyOnly.Headers.Add(OperatorFixture.PanelHeader, "1");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(keyOnly)).StatusCode);
    }

    [Fact]
    public async Task A_wrong_key_without_a_session_is_401_on_the_workflow_steps()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/workorders") { Content = OperatorFixture.Json("{}") };
        request.Headers.Add("X-Api-Key", "nope");

        await AssertProblemAsync(await client.SendAsync(request), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Unknown_ids_still_answer_404_for_an_operator()
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);

        await AssertProblemAsync(await client.PostAsync($"/api/serialization/{Unknown}/print", null), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.PostAsync($"/api/workorders/{Unknown}/aggregate", null), HttpStatusCode.NotFound);
    }
}

public class OperatorWorkflowTests
{
    [Fact]
    public async Task An_operator_runs_a_work_order_from_creation_to_a_consistent_completed_order()
    {
        using var factory = OperatorFixture.Factory();
        using var client = await OperatorFixture.SignedInAsync(factory);

        var order = await OperatorFixture.CreateOrderAsync(client, quantity: 12);
        Assert.Equal(WorkOrderStatus.Created, order.Status);

        await VerifyAllAsync(client, order.Id); // print (repeated until nothing is left), verify, manual check of rejected serials

        var aggregated = await (await client.PostAsync($"/api/workorders/{order.Id}/aggregate", null)).ExpectAsync<AggregationResultDto>(HttpStatusCode.OK);
        Assert.Equal(12, aggregated.TotalSerials);

        var detail = await DetailAsync(client, order.Id);
        Assert.Equal(WorkOrderStatus.Completed, detail.Status);
        Assert.All(detail.SerialNumbers, s => Assert.Equal(SerialNumberStatus.Aggregated, s.Status));
        Assert.Equal(12, detail.AggregatedSerials);
        Assert.Equal(aggregated.TotalBoxes, detail.TotalBoxes);
        Assert.Equal(aggregated.TotalPallets, detail.TotalPallets);
        Assert.Equal(detail.TotalBoxes, detail.PackingUnits.Sum(p => p.Type == PackingUnitType.Pallet ? p.Children.Count : 0));
        Assert.Equal(12, detail.PackingUnits.SelectMany(p => p.Children).Sum(b => b.ItemCount));

        // The order is visible to anybody, signed in or not
        using var anonymous = OperatorFixture.Client(factory, panel: false);
        Assert.Equal(WorkOrderStatus.Completed, (await DetailAsync(anonymous, order.Id)).Status);
    }

    [Fact]
    public async Task The_work_order_caps_apply_to_an_operator_exactly_as_to_the_key()
    {
        using var factory = OperatorFixture.Factory(new() { ["Limits:MaxWorkOrderQuantity"] = "5", ["Limits:MaxLiveWorkOrders"] = "42" });
        using var client = await OperatorFixture.SignedInAsync(factory);
        var productId = await OperatorFixture.SeededProductAsync(client);

        async Task<HttpResponseMessage> Create(int quantity, int start) => await client.PostAsJsonAsync("/api/workorders",
            new CreateWorkOrderDto { ProductId = productId, Quantity = quantity, LotNumber = "CAP", ExpiryDate = new DateOnly(2028, 6, 30), SerialStart = start });

        var detail = await ProblemDetailAsync(await Create(6, 800_000), HttpStatusCode.BadRequest);
        Assert.Contains("at most 5", detail);

        // The sample data holds 41 live work orders: one more fits, the next does not
        Assert.Equal(HttpStatusCode.Created, (await Create(5, 810_000)).StatusCode);
        await AssertProblemAsync(await Create(5, 820_000), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task The_stored_serial_cap_applies_to_an_operator()
    {
        using var factory = OperatorFixture.Factory(new() { ["Limits:MaxStoredSerialNumbers"] = "50" });
        using var client = await OperatorFixture.SignedInAsync(factory);
        var productId = await OperatorFixture.SeededProductAsync(client);

        var response = await client.PostAsJsonAsync("/api/workorders",
            new CreateWorkOrderDto { ProductId = productId, Quantity = 5, LotNumber = "CAP", ExpiryDate = new DateOnly(2028, 6, 30), SerialStart = 830_000 });

        await AssertProblemAsync(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task The_write_rate_limit_applies_to_an_operator()
    {
        using var factory = OperatorFixture.Factory(new()
        {
            ["RateLimit:Enabled"] = "true", ["RateLimit:WriteLimit"] = "5", ["RateLimit:LoginLimit"] = "100", ["RateLimit:WindowSeconds"] = "60"
        });
        using var client = OperatorFixture.Client(factory, remoteIp: "198.51.100.20");
        await OperatorFixture.LoginAsync(client); // write 1
        var order = await OperatorFixture.CreateOrderAsync(client, 3); // write 2, a tiny order (the first seeded one holds hundreds of serials)

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/serialization/{order.Id}/print", null)).StatusCode); // write 3
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/serialization/{order.Id}/verify", null)).StatusCode); // write 4
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/serialization/{order.Id}/print", null)).StatusCode); // write 5
        var limited = await client.PostAsync($"/api/serialization/{order.Id}/print", null);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests);
        Assert.True(limited.Headers.RetryAfter is not null);
    }
}

public class LoginRateLimitTests
{
    private static Dictionary<string, string?> Limits(int logins) => new()
    {
        ["RateLimit:Enabled"] = "true", ["RateLimit:LoginLimit"] = logins.ToString(), ["RateLimit:WriteLimit"] = "100", ["RateLimit:PermitLimit"] = "1000"
    };

    [Fact]
    public async Task Sign_in_attempts_are_limited_per_client_address_and_answer_429_like_the_other_limits()
    {
        using var factory = OperatorFixture.Factory(Limits(3));
        using var client = OperatorFixture.Client(factory, remoteIp: "198.51.100.30");

        for (var attempt = 0; attempt < 3; attempt++)
            await AssertProblemAsync(await OperatorFixture.LoginAsync(client, password: "wrong"), HttpStatusCode.Unauthorized);

        var limited = await OperatorFixture.LoginAsync(client); // even the right password is not tried any more
        var detail = await ProblemDetailAsync(limited, HttpStatusCode.TooManyRequests);
        Assert.Contains("Retry-After", detail);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.False((await client.GetJsonAsync<SessionDto>("/api/auth/session"))!.SignedIn);

        // Another address has its own budget; the window ending frees this one again
        using var other = OperatorFixture.Client(factory, remoteIp: "198.51.100.31");
        Assert.Equal(HttpStatusCode.NoContent, (await OperatorFixture.LoginAsync(other)).StatusCode);
        await Task.Delay(TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData("/api/auth/login/")]
    [InlineData("/API/Auth/Login")]
    [InlineData("/api/auth/login/?x=1")]
    public async Task Spelling_variants_of_the_login_address_share_the_login_limit(string path)
    {
        using var factory = OperatorFixture.Factory(Limits(3));
        using var client = OperatorFixture.Client(factory, remoteIp: "198.51.100.40");

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await client.PostAsJsonAsync(path, new LoginDto { Email = OperatorFixture.Email, Password = "wrong" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var limited = await client.PostAsJsonAsync(path, new LoginDto { Email = OperatorFixture.Email, Password = "wrong" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        // The plain address draws on the same budget
        Assert.Equal(HttpStatusCode.TooManyRequests, (await OperatorFixture.LoginAsync(client)).StatusCode);
    }

    [Fact]
    public async Task Only_the_login_endpoint_has_the_login_limit()
    {
        using var factory = OperatorFixture.Factory(Limits(1));
        using var client = OperatorFixture.Client(factory, remoteIp: "198.51.100.32");

        Assert.Equal(HttpStatusCode.NoContent, (await OperatorFixture.LoginAsync(client)).StatusCode);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/session")).StatusCode);
    }

    [Fact]
    public async Task The_login_limit_is_off_with_the_rate_limiter()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory, remoteIp: "198.51.100.33");

        for (var attempt = 0; attempt < 15; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await OperatorFixture.LoginAsync(client, password: "wrong")).StatusCode);
    }

    [Fact]
    public void A_login_limit_below_one_is_refused_at_startup()
    {
        using var factory = OperatorFixture.Factory(Limits(0));
        var e = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("LoginLimit", e.ToString());
    }
}

public class OperatorOpenApiTests
{
    private static async Task<JsonElement> DocumentAsync(HttpClient client) => await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

    [Fact]
    public async Task With_sign_in_the_document_describes_the_endpoints_the_cookie_scheme_and_exactly_the_workflow_operations()
    {
        using var factory = OperatorFixture.Factory();
        using var client = OperatorFixture.Client(factory);
        var doc = await DocumentAsync(client);

        var paths = doc.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/auth/login", out var login));
        Assert.True(paths.TryGetProperty("/api/auth/logout", out _));
        Assert.True(paths.TryGetProperty("/api/auth/session", out _));
        Assert.False(login.GetProperty("post").TryGetProperty("security", out _)); // anonymous

        var scheme = doc.GetProperty("components").GetProperty("securitySchemes").GetProperty("OperatorSession");
        Assert.Equal("cookie", scheme.GetProperty("in").GetString());
        Assert.Equal("trackflow.session", scheme.GetProperty("name").GetString());

        var operatorOps = new List<string>();
        foreach (var path in paths.EnumerateObject().Where(p => !p.Name.StartsWith("/api/auth")))
            foreach (var verb in path.Value.EnumerateObject().Where(v => v.Name == "post"))
                if (verb.Value.TryGetProperty("security", out var security) && security.GetArrayLength() == 2)
                    operatorOps.Add(path.Name);

        Assert.Equal(
            ["/api/Serialization/{serialId}/retry-verify", "/api/Serialization/{serialId}/verify-single", "/api/Serialization/{workOrderId}/print",
             "/api/Serialization/{workOrderId}/print/{count}", "/api/Serialization/{workOrderId}/verify", "/api/WorkOrders", "/api/WorkOrders/{id}/aggregate",
             "/api/WorkOrders/{id}/boxes", "/api/WorkOrders/{id}/pallets"],
            operatorOps.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Without_sign_in_the_document_has_no_auth_endpoints_and_no_cookie_scheme()
    {
        using var factory = new ConfiguredApiFactory();
        using var client = factory.CreateApiClient(withKey: false);
        var doc = await DocumentAsync(client);

        Assert.DoesNotContain(doc.GetProperty("paths").EnumerateObject(), p => p.Name.StartsWith("/api/auth"));
        Assert.False(doc.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("OperatorSession", out _));
    }
}
