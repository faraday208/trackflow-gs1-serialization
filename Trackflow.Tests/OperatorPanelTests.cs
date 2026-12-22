using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using Trackflow.Shared.Http;
using Trackflow.Web.Components;
using Trackflow.Web.Layout;
using Trackflow.Web.Model;
using Trackflow.Web.Pages;
using Trackflow.Web.Services;

namespace Trackflow.Tests;

/// <summary>One request the panel made, as the API would have seen it.</summary>
internal sealed record PanelRequest(string Method, string Path, string? PanelHeader, string Body);

/// <summary>A panel on a scripted API: meta, session, sign-in and workflow answers, and a record of every request.</summary>
public abstract class OperatorPanelTestBase : BunitContext
{
    internal const string DemoEmail = "operator@trackflow.example";
    internal const string DemoPassword = "user1234";

    internal List<PanelRequest> Requests { get; } = new();
    internal MetaDto Meta { get; set; } = new()
    {
        Version = "2.0.0", Demo = true, WriteProtected = true,
        SignIn = new SignInInfoDto { Available = true, Email = DemoEmail, Password = DemoPassword }
    };
    internal SessionDto SessionAnswer { get; set; } = new();
    internal List<ProductDto> Products { get; set; } = [];
    internal Func<PanelRequest, HttpResponseMessage?>? Script { get; set; }
    /// <summary>When set, answers to POST requests wait for it (to look at the busy state).</summary>
    internal TaskCompletionSource? Gate { get; set; }
    /// <summary>When set, the answer to the meta request waits for it (the session is not known yet).</summary>
    internal TaskCompletionSource? MetaGate { get; set; }

    protected OperatorPanelTestBase()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(new TrackflowApi(new HttpClient(new Handler(this)) { BaseAddress = new Uri("http://panel.test/") }));
        Services.AddSingleton(sp => new PanelMeta(sp.GetRequiredService<TrackflowApi>()));
        Services.AddSingleton(sp => new OperatorSession(sp.GetRequiredService<TrackflowApi>(), sp.GetRequiredService<PanelMeta>()));
        Services.AddSingleton(sp => new BrowseChoice(sp.GetRequiredService<Microsoft.JSInterop.IJSRuntime>()));
    }

    internal OperatorSession Session => Services.GetRequiredService<OperatorSession>();

    internal NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    internal async Task SignedInAsync()
    {
        SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail, Role = "operator" };
        await Session.LoadAsync();
    }

    internal static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => StubApiHandler.Json(value, status);

    internal static HttpResponseMessage Problem(HttpStatusCode status, string detail, object? errors = null) => new(status)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { title = "Problem", status = (int)status, detail, errors }), Encoding.UTF8, "application/problem+json")
    };

    private sealed class Handler(OperatorPanelTestBase owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var header = request.Headers.TryGetValues(PanelRequestHeader, out var values) ? string.Join(",", values) : null;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var recorded = new PanelRequest(request.Method.Method, request.RequestUri!.AbsolutePath, header, body);
            owner.Requests.Add(recorded);

            if (request.Method != HttpMethod.Get && owner.Gate is { } gate)
                await gate.Task;

            if (recorded.Path == "/api/meta" && owner.MetaGate is { } metaGate)
                await metaGate.Task;

            if (owner.Script?.Invoke(recorded) is { } scripted)
                return scripted;

            return (request.Method.Method, recorded.Path) switch
            {
                ("GET", "/api/meta") => StubApiHandler.Json(owner.Meta),
                ("GET", "/api/auth/session") => StubApiHandler.Json(owner.SessionAnswer),
                ("GET", "/api/products") => StubApiHandler.Json(owner.Products),
                ("POST", "/api/auth/logout") => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => Problem(HttpStatusCode.NotFound, "no")
            };
        }
    }

    private const string PanelRequestHeader = Trackflow.Shared.Http.PanelRequest.HeaderName;
}

public class SignInLinkTests
{
    [Theory]
    [InlineData("/work-orders", "/work-orders")]
    [InlineData("/work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001?node=abc", "/work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001?node=abc")]
    [InlineData("/work-orders/new#top", "/work-orders/new#top")]
    [InlineData("/", "/")]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("work-orders", "/")] // no leading slash: not a path of this panel as written
    [InlineData("https://evil.example/", "/")]
    [InlineData("http://evil.example/", "/")]
    [InlineData("//evil.example/x", "/")] // protocol-relative
    [InlineData("/\\evil.example", "/")] // browsers read /\ as //
    [InlineData("/ok\\path", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("/work-orders\r\nSet-Cookie: x=1", "/")]
    [InlineData("/work-orders\t", "/")]
    [InlineData("/sign-in", "/")] // never back to the form it came from
    [InlineData("/sign-in/?returnUrl=%2Fx", "/")]
    [InlineData("/Sign-In#x", "/")]
    [InlineData("/sign-in-help", "/sign-in-help")]
    public void Only_a_path_of_the_panel_may_be_returned_to(string? given, string expected) => Assert.Equal(expected, SignInLink.Sanitize(given));

    [Fact]
    public void An_overlong_address_is_not_returned_to() => Assert.Equal("/", SignInLink.Sanitize("/" + new string('a', 2048)));

    [Fact]
    public void The_link_escapes_the_return_path_and_the_router_address_gets_its_slash()
    {
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2Fnew", SignInLink.To("/work-orders/new"));
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2Fabc%3Fnode%3D1", SignInLink.To("/work-orders/abc?node=1"));
        Assert.Equal("/work-orders/abc?node=1", SignInLink.ReturnPathOf("work-orders/abc?node=1"));
        Assert.Equal("/", SignInLink.ReturnPathOf(""));
        // What the link carries survives the round trip through the sanitiser
        Assert.Equal("/work-orders/abc?node=1", SignInLink.Sanitize(Uri.UnescapeDataString(SignInLink.To("/work-orders/abc?node=1")["sign-in?returnUrl=".Length..])));
    }
}

public class NewWorkOrderFormTests
{
    private static NewWorkOrderForm Valid() => new()
    {
        ProductIdText = Guid.NewGuid().ToString(), Lot = " LOT-1 ", QuantityText = "24", ExpiryText = "2028-06-30",
        SerialStartText = "500", BoxCapacityText = "6", PalletCapacityText = "4"
    };

    [Fact]
    public void A_filled_in_form_is_valid_and_becomes_the_request_with_the_lot_trimmed()
    {
        var form = Valid();

        Assert.Empty(form.Validate());
        var dto = form.ToDto();
        Assert.Equal(Guid.Parse(form.ProductIdText), dto.ProductId);
        Assert.Equal("LOT-1", dto.LotNumber);
        Assert.Equal(24, dto.Quantity);
        Assert.Equal(new DateOnly(2028, 6, 30), dto.ExpiryDate);
        Assert.Equal(500, dto.SerialStart);
        Assert.Equal(6, dto.BoxCapacity);
        Assert.Equal(4, dto.PalletCapacity);
    }

    [Fact]
    public void Every_rule_of_the_api_is_checked_per_field()
    {
        var errors = new NewWorkOrderForm
        {
            ProductIdText = "", Lot = "  ", QuantityText = "0", ExpiryText = "", SerialStartText = "-1", BoxCapacityText = "0", PalletCapacityText = "x"
        }.Validate();

        Assert.Equal(NewWorkOrderForm.Fields.Order(), errors.Keys.Order());
    }

    [Theory]
    [InlineData("Quantity", "0", false)]
    [InlineData("Quantity", "1", true)]
    [InlineData("Quantity", "10000", true)]
    [InlineData("Quantity", "10001", false)]
    [InlineData("Quantity", "12.5", false)]
    [InlineData("Quantity", "", false)]
    [InlineData("SerialStart", "0", true)]
    [InlineData("SerialStart", "-1", false)]
    [InlineData("SerialStart", "abc", false)]
    [InlineData("BoxCapacity", "1", true)]
    [InlineData("BoxCapacity", "0", false)]
    [InlineData("PalletCapacity", "1", true)]
    [InlineData("PalletCapacity", "-3", false)]
    [InlineData("ExpiryDate", "2028-02-30", false)]
    [InlineData("ExpiryDate", "30.06.2028", false)]
    [InlineData("ExpiryDate", "2028-06-30", true)]
    [InlineData("LotNumber", "12345678901234567890", true)] // 20 characters: the GS1 limit
    [InlineData("LotNumber", "123456789012345678901", false)]
    [InlineData("ProductId", "not-a-guid", false)]
    public void Single_fields_follow_the_server_limits(string field, string text, bool valid)
    {
        var form = Valid();
        switch (field)
        {
            case "Quantity": form.QuantityText = text; break;
            case "SerialStart": form.SerialStartText = text; break;
            case "BoxCapacity": form.BoxCapacityText = text; break;
            case "PalletCapacity": form.PalletCapacityText = text; break;
            case "ExpiryDate": form.ExpiryText = text; break;
            case "LotNumber": form.Lot = text; break;
            case "ProductId": form.ProductIdText = text; break;
        }

        Assert.Equal(valid, !form.Validate().ContainsKey(field));
    }

    [Fact]
    public void The_serial_range_must_stay_inside_the_integers()
    {
        var form = Valid();
        form.SerialStartText = int.MaxValue.ToString();
        form.QuantityText = "2";
        Assert.True(form.Validate().ContainsKey("SerialStart"));

        form.QuantityText = "1";
        Assert.Empty(form.Validate());
    }

    private static ApiException Refused(string detail, IReadOnlyDictionary<string, string[]>? errors = null, HttpStatusCode status = HttpStatusCode.BadRequest) =>
        new(status, "Problem", detail, errors);

    [Theory]
    [InlineData("Quantity must be at most 200", "Quantity")]
    [InlineData("Box capacity must be greater than 0", "BoxCapacity")]
    [InlineData("Pallet capacity must be greater than 0", "PalletCapacity")]
    [InlineData("Serial start must not be negative", "SerialStart")]
    [InlineData("Serial range 0000000001-0000000024 overlaps serial numbers already used", "SerialStart")]
    [InlineData("Lot number is required", "LotNumber")]
    [InlineData("Product not found", "ProductId")]
    public void A_refusal_that_starts_with_a_field_lands_on_that_field(string detail, string field)
    {
        var (fields, general) = NewWorkOrderForm.Sort(Refused(detail));

        Assert.Equal(detail, fields[field]);
        Assert.Single(fields);
        Assert.Null(general);
    }

    [Fact]
    public void Binding_errors_land_on_their_fields_whatever_the_casing_and_prefix()
    {
        var errors = new Dictionary<string, string[]>
        {
            ["$.expiryDate"] = ["The JSON value could not be converted."],
            ["LotNumber"] = ["The LotNumber field is required.", "Second."],
            ["unknownField"] = ["ignored"]
        };

        var (fields, general) = NewWorkOrderForm.Sort(Refused("The request is invalid.", errors));

        Assert.Equal("The JSON value could not be converted.", fields["ExpiryDate"]);
        Assert.Equal("The LotNumber field is required. Second.", fields["LotNumber"]);
        Assert.Equal(2, fields.Count);
        Assert.Null(general);
    }

    [Fact]
    public void A_refusal_without_a_field_is_the_general_message()
    {
        var (fields, general) = NewWorkOrderForm.Sort(Refused("The limit of 60 work orders is reached. Delete a work order before creating another.", status: HttpStatusCode.Conflict));
        Assert.Empty(fields);
        Assert.Equal("The limit of 60 work orders is reached. Delete a work order before creating another.", general);

        var (_, noDetail) = NewWorkOrderForm.Sort(new ApiException(HttpStatusCode.TooManyRequests, null, null));
        Assert.Contains("429", noDetail);
    }
}

public class OperatorSessionTests : OperatorPanelTestBase
{
    [Fact]
    public async Task Without_sign_in_on_the_deployment_the_session_stays_unavailable_and_asks_nothing_more()
    {
        Meta = new MetaDto { Version = "2.0.0" };

        await Session.LoadAsync();

        Assert.False(Session.Available);
        Assert.False(Session.SignedIn);
        Assert.Null(Session.DemoEmail);
        Assert.DoesNotContain(Requests, r => r.Path == "/api/auth/session");
    }

    [Fact]
    public async Task An_unreachable_meta_is_the_same_as_no_sign_in()
    {
        Script = r => r.Path == "/api/meta" ? Problem(HttpStatusCode.ServiceUnavailable, "down") : null;

        await Session.LoadAsync();

        Assert.False(Session.Available);
    }

    [Fact]
    public async Task With_sign_in_the_demo_account_and_the_current_session_are_read_once()
    {
        var changes = 0;
        Session.Changed += () => changes++;

        await Session.LoadAsync();
        await Session.LoadAsync();

        Assert.True(Session.Available);
        Assert.False(Session.SignedIn);
        Assert.Equal(DemoEmail, Session.DemoEmail);
        Assert.Equal(DemoPassword, Session.DemoPassword);
        Assert.Equal(1, Requests.Count(r => r.Path == "/api/auth/session"));
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_visitor_with_a_live_session_is_signed_in_from_the_start()
    {
        await SignedInAsync();

        Assert.True(Session.SignedIn);
        Assert.Equal(DemoEmail, Session.Email);
    }

    [Fact]
    public async Task A_failing_session_call_means_not_signed_in()
    {
        SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail };
        Script = r => r.Path == "/api/auth/session" ? Problem(HttpStatusCode.InternalServerError, "boom") : null;

        await Session.LoadAsync();

        Assert.True(Session.Available);
        Assert.False(Session.SignedIn);
        Assert.Null(Session.Email);
    }

    [Fact]
    public async Task Signing_in_posts_the_credentials_with_the_panel_header_then_reads_the_session()
    {
        await Session.LoadAsync();
        Script = r =>
        {
            if (r.Path != "/api/auth/login")
                return null;
            SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail, Role = "operator" };
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        await Session.SignInAsync(DemoEmail, DemoPassword);

        var login = Requests.Single(r => r.Path == "/api/auth/login");
        Assert.Equal("POST", login.Method);
        Assert.Equal("1", login.PanelHeader);
        using var body = JsonDocument.Parse(login.Body);
        Assert.Equal(DemoEmail, body.RootElement.GetProperty("email").GetString());
        Assert.Equal(DemoPassword, body.RootElement.GetProperty("password").GetString());
        Assert.True(Session.SignedIn);
        Assert.Equal(DemoEmail, Session.Email);
        Assert.False(Session.Expired);
    }

    [Fact]
    public async Task A_refused_sign_in_throws_and_leaves_the_visitor_signed_out()
    {
        await Session.LoadAsync();
        Script = r => r.Path == "/api/auth/login" ? Problem(HttpStatusCode.Unauthorized, "The email or password is not correct.") : null;

        var e = await Assert.ThrowsAsync<ApiException>(() => Session.SignInAsync(DemoEmail, "wrong"));

        Assert.Equal(HttpStatusCode.Unauthorized, e.StatusCode);
        Assert.False(Session.SignedIn);
    }

    [Fact]
    public async Task Signing_out_tells_the_server_and_clears_the_state_even_when_the_server_cannot_be_told()
    {
        await SignedInAsync();
        await Session.SignOutAsync();
        var logout = Requests.Single(r => r.Path == "/api/auth/logout");
        Assert.Equal("1", logout.PanelHeader);
        Assert.False(Session.SignedIn);
        Assert.Null(Session.Email);

        await SignedInAsync();
        Script = r => r.Path == "/api/auth/logout" ? Problem(HttpStatusCode.ServiceUnavailable, "down") : null;
        var signedIn = Session.SignedIn;
        // The state of a failed sign-out is the same as that of a successful one
        await Session.SignOutAsync();
        Assert.False(Session.SignedIn);
        Assert.False(signedIn && Session.SignedIn);
    }

    [Fact]
    public async Task An_ended_session_signs_the_panel_out_and_is_reported_once_until_dismissed_or_replaced()
    {
        await SignedInAsync();
        var changes = 0;
        Session.Changed += () => changes++;

        Session.Expire();
        Session.Expire(); // nobody is signed in any more: nothing to report twice

        Assert.False(Session.SignedIn);
        Assert.True(Session.Expired);
        Assert.Equal(1, changes);

        Session.DismissExpired();
        Assert.False(Session.Expired);
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Signing_in_again_clears_the_expired_notice()
    {
        await SignedInAsync();
        Session.Expire();
        Script = r =>
        {
            if (r.Path != "/api/auth/login")
                return null;
            SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail };
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        await Session.SignInAsync(DemoEmail, DemoPassword);

        Assert.False(Session.Expired);
        Assert.True(Session.SignedIn);
    }

    [Fact]
    public async Task Every_workflow_write_of_the_api_client_carries_the_panel_header()
    {
        var api = Services.GetRequiredService<TrackflowApi>();
        var id = Guid.NewGuid();
        Script = r => r.Path switch
        {
            "/api/workorders" => Json(new WorkOrderDto { Id = id }, HttpStatusCode.Created),
            var p when p.EndsWith("/print") => Json(new PrintBatchResult()),
            var p when p.EndsWith("/verify") => Json(new VerifyBatchResult()),
            var p when p.EndsWith("/aggregate") => Json(new AggregationResultDto()),
            _ => null
        };

        await api.CreateWorkOrderAsync(new CreateWorkOrderDto { ProductId = id, Quantity = 1, LotNumber = "L", ExpiryDate = new DateOnly(2028, 1, 1) });
        await api.PrintAllAsync(id);
        await api.VerifyAllAsync(id);
        await api.AggregateAsync(id);
        await api.LoginAsync("a", "b").ContinueWith(_ => { }); // answered 404 by the script: only the header matters
        await api.LogoutAsync();

        var writes = Requests.Where(r => r.Method == "POST").ToList();
        Assert.Equal(6, writes.Count);
        Assert.All(writes, w => Assert.Equal("1", w.PanelHeader));
        Assert.All(Requests.Where(r => r.Method == "GET"), r => Assert.Null(r.PanelHeader));
        // The create body is the API's wire format
        using var body = JsonDocument.Parse(writes[0].Body);
        Assert.Equal("L", body.RootElement.GetProperty("lotNumber").GetString());
        Assert.Equal("2028-01-01", body.RootElement.GetProperty("expiryDate").GetString());
    }
}

public class TopBarSessionTests : OperatorPanelTestBase
{
    [Fact]
    public async Task Without_sign_in_on_the_deployment_the_bar_shows_nothing_new()
    {
        Meta = new MetaDto { Version = "2.0.0" };
        var cut = Render<TopBarSession>();
        await Session.LoadAsync();
        cut.Render();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public async Task A_visitor_gets_a_sign_in_link_that_returns_to_the_current_screen()
    {
        Navigation.NavigateTo("/work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001?node=abc");
        var cut = Render<TopBarSession>();
        await cut.InvokeAsync(Session.LoadAsync);
        cut.Render();

        var link = cut.Find("a");
        Assert.Equal("Sign in", link.TextContent);
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2F3f2b8a52-1111-4a2b-9c3d-000000000001%3Fnode%3Dabc", link.GetAttribute("href"));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public async Task A_signed_in_operator_sees_the_account_and_signs_out_with_a_button()
    {
        SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail, Role = "operator" };
        var cut = Render<TopBarSession>();
        await cut.InvokeAsync(Session.LoadAsync);
        cut.Render();

        Assert.Contains(DemoEmail, cut.Find(".topbar-account").TextContent);
        Assert.Contains("Signed in as", cut.Find(".topbar-account .visually-hidden").TextContent);
        Assert.Empty(cut.FindAll("a"));

        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Sign in", cut.Find("a").TextContent));
        Assert.Contains(Requests, r => r.Path == "/api/auth/logout");
    }

    [Fact]
    public async Task Signing_out_on_the_new_work_order_form_leaves_it()
    {
        Navigation.NavigateTo("/work-orders/new");
        SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail };
        var cut = Render<TopBarSession>();
        await cut.InvokeAsync(Session.LoadAsync);
        cut.Render();

        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.EndsWith("/work-orders", Navigation.Uri));
    }

    [Fact]
    public async Task The_bar_follows_the_session_when_it_changes()
    {
        var cut = Render<TopBarSession>();
        await cut.InvokeAsync(Session.LoadAsync);
        cut.Render();
        Assert.Equal("Sign in", cut.Find("a").TextContent);

        SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail };
        Script = r => r.Path == "/api/auth/login" ? new HttpResponseMessage(HttpStatusCode.NoContent) : null;
        await cut.InvokeAsync(() => Session.SignInAsync(DemoEmail, DemoPassword));

        cut.WaitForAssertion(() => Assert.Contains(DemoEmail, cut.Find(".topbar-account").TextContent));
    }
}

public class SessionNoticeTests : OperatorPanelTestBase
{
    [Fact]
    public async Task An_ended_session_shows_a_clear_message_with_a_way_back_in_that_can_be_dismissed()
    {
        Navigation.NavigateTo("/work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001");
        await SignedInAsync();
        var cut = Render<SessionNotice>();
        Assert.Empty(cut.Markup.Trim());

        await cut.InvokeAsync(Session.Expire);

        cut.WaitForAssertion(() => Assert.Equal("You have been signed out", cut.Find("h2").TextContent));
        Assert.Equal("alert", cut.Find(".notice").GetAttribute("role"));
        Assert.Contains("last action was not carried out", cut.Find(".notice").TextContent);
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2F3f2b8a52-1111-4a2b-9c3d-000000000001", cut.Find("a").GetAttribute("href"));

        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.Markup.Trim()));
    }
}

public class SessionNoticeNavigationTests : OperatorPanelTestBase
{
    [Fact]
    public async Task The_way_back_in_follows_the_screen_the_visitor_moves_to()
    {
        Navigation.NavigateTo("/work-orders");
        await SignedInAsync();
        var cut = Render<SessionNotice>();
        await cut.InvokeAsync(Session.Expire);
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders", cut.Find("a").GetAttribute("href"));

        await cut.InvokeAsync(() => Navigation.NavigateTo("/trace"));

        cut.WaitForAssertion(() => Assert.Equal("sign-in?returnUrl=%2Ftrace", cut.Find("a").GetAttribute("href")));
    }
}

public class SignInSwitchesOnTheFormTests : OperatorPanelTestBase
{
    [Fact]
    public async Task Signing_in_from_the_top_bar_while_on_the_form_loads_the_products_then()
    {
        await Session.LoadAsync();
        Products = [new ProductDto { Id = Guid.NewGuid(), Name = "Example Tablets", GTIN = "00614141123452" }];
        Navigation.NavigateTo("/work-orders/new");
        var cut = Render<NewWorkOrder>();
        Assert.Empty(cut.FindAll("form"));

        SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail };
        Script = r => r.Path == "/api/auth/login" ? new HttpResponseMessage(HttpStatusCode.NoContent) : null;
        await cut.InvokeAsync(() => Session.SignInAsync(DemoEmail, DemoPassword));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("form")));
        Assert.Single(Requests, r => r.Path == "/api/products");
    }

    [Fact]
    public async Task Capacity_errors_are_shown_at_the_box_and_pallet_fields_and_focus_goes_to_the_first()
    {
        await SignedInAsync();
        Products = [new ProductDto { Id = Guid.NewGuid(), Name = "Example Tablets", GTIN = "00614141123452" }];
        Navigation.NavigateTo("/work-orders/new");
        var cut = Render<NewWorkOrder>();
        cut.WaitForState(() => cut.FindAll(".skeleton").Count == 0);
        cut.Find("#wo-box").Input("0");
        cut.Find("#wo-pallet").Input("0");

        cut.Find("form").Submit();

        Assert.NotNull(cut.Find("#wo-box-error"));
        Assert.NotNull(cut.Find("#wo-pallet-error"));
        Assert.Equal("wo-box", JSInterop.Invocations.Last(i => i.Identifier == "trackflow.focusById").Arguments[0]);
    }
}

public class SignInPageTests : OperatorPanelTestBase
{
    private IRenderedComponent<SignIn> Open(string query = "")
    {
        Navigation.NavigateTo("/sign-in" + query);
        var cut = Render<SignIn>();
        cut.WaitForState(() => cut.FindAll(".skeleton").Count == 0);
        return cut;
    }

    private void ScriptLogin(HttpResponseMessage answer)
    {
        Script = r =>
        {
            if (r.Path != "/api/auth/login")
                return null;
            if (answer.IsSuccessStatusCode)
                SessionAnswer = new SessionDto { SignedIn = true, Email = DemoEmail, Role = "operator" };
            return answer;
        };
    }

    [Fact]
    public void The_form_has_labelled_fields_with_the_right_autocomplete_and_the_demo_account_beside_it()
    {
        var cut = Open();

        Assert.Equal("Sign in", cut.Find("h1").TextContent);
        Assert.Equal("Email", cut.Find("label[for=signin-email]").TextContent);
        Assert.Equal("Password", cut.Find("label[for=signin-password]").TextContent);
        var email = cut.Find("#signin-email");
        Assert.Equal("email", email.GetAttribute("type"));
        Assert.Equal("username", email.GetAttribute("autocomplete"));
        var password = cut.Find("#signin-password");
        Assert.Equal("password", password.GetAttribute("type"));
        Assert.Equal("current-password", password.GetAttribute("autocomplete"));

        Assert.Equal("Demo account", cut.Find("#demo-account-title").TextContent);
        Assert.Equal(DemoEmail, cut.Find("#demo-email").TextContent);
        Assert.Equal(DemoPassword, cut.Find("#demo-password").TextContent);
        Assert.Contains("code", cut.Find("#demo-email").ClassList);
        Assert.Contains("code", cut.Find("#demo-password").ClassList);
        Assert.Equal("Fill in", cut.FindAll("button").Single(b => b.TextContent == "Fill in").TextContent);

        var lede = cut.Find(".lede").TextContent;
        Assert.Contains("create work orders, print, verify and pack", lede);
        Assert.Contains("Deleting and resetting stay with the API key holder", lede);
        Assert.Contains("resets every night", lede);
    }

    [Fact]
    public void Fill_in_puts_the_demo_account_into_the_fields_and_keeps_the_focus_on_the_form()
    {
        var cut = Open();

        cut.FindAll("button").Single(b => b.TextContent == "Fill in").Click();

        Assert.Equal(DemoEmail, cut.Find("#signin-email").GetAttribute("value"));
        Assert.Equal(DemoPassword, cut.Find("#signin-password").GetAttribute("value"));
    }

    [Fact]
    public void A_deployment_without_sign_in_says_so_and_shows_no_form()
    {
        Meta = new MetaDto { Version = "2.0.0" };

        var cut = Open();

        Assert.Empty(cut.FindAll("form"));
        Assert.Contains("Sign-in is not offered on this deployment", cut.Find(".lede").TextContent);
        Assert.Equal("work-orders", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public async Task A_visitor_who_is_already_signed_in_can_continue_or_sign_out()
    {
        await SignedInAsync();
        var cut = Open("?returnUrl=%2Fwork-orders%2Fnew");

        Assert.Contains(DemoEmail, cut.Find(".lede").TextContent);
        Assert.Equal("/work-orders/new", cut.Find("a.btn-primary").GetAttribute("href"));

        cut.FindAll("button").Single(b => b.TextContent == "Sign out").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("form")));
        Assert.Contains(Requests, r => r.Path == "/api/auth/logout");
    }

    [Fact]
    public void A_successful_sign_in_goes_back_to_where_the_visitor_came_from()
    {
        ScriptLogin(new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = Open("?returnUrl=%2Fwork-orders%2F3f2b8a52-1111-4a2b-9c3d-000000000001%3Fnode%3Dabc");
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input(DemoPassword);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.EndsWith("/work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001?node=abc", Navigation.Uri));
        var login = Requests.Single(r => r.Path == "/api/auth/login");
        Assert.Equal("1", login.PanelHeader);
    }

    [Fact]
    public void Without_a_return_address_it_goes_to_the_start_page_which_opens_the_featured_work_order()
    {
        ScriptLogin(new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = Open();
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input(DemoPassword);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Navigation.Uri));
    }

    [Theory]
    [InlineData("?returnUrl=https%3A%2F%2Fevil.example%2F")]
    [InlineData("?returnUrl=%2F%2Fevil.example")]
    [InlineData("?returnUrl=javascript%3Aalert(1)")]
    [InlineData("?returnUrl=%2F%5Cevil.example")]
    public void A_return_address_outside_the_panel_is_ignored(string query)
    {
        ScriptLogin(new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = Open(query);
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input(DemoPassword);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Navigation.Uri));
    }

    [Fact]
    public void Empty_fields_are_not_sent_and_say_what_is_missing()
    {
        var cut = Open();

        cut.Find("form").Submit();

        Assert.Equal("Enter the email and the password.", cut.Find("#signin-error").TextContent);
        Assert.DoesNotContain(Requests, r => r.Path == "/api/auth/login");
        Assert.Equal("alert", cut.Find("#signin-error").GetAttribute("role"));
        Assert.Equal("signin-error", cut.Find("#signin-email").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void A_wrong_password_shows_the_error_moves_the_focus_to_it_and_stays_on_the_page()
    {
        ScriptLogin(Problem(HttpStatusCode.Unauthorized, "The email or password is not correct."));
        var cut = Open();
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input("nope");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("The email or password is not correct", cut.Find("#signin-error").TextContent));
        Assert.Equal("http://localhost/sign-in", Navigation.Uri);
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
        Assert.Null(cut.Find("button[type=submit]").GetAttribute("disabled")); // can be tried again
    }

    [Fact]
    public void Too_many_attempts_say_to_wait()
    {
        ScriptLogin(Problem(HttpStatusCode.TooManyRequests, "Too many requests"));
        var cut = Open();
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input(DemoPassword);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Too many sign-in attempts", cut.Find("#signin-error").TextContent));
    }

    [Fact]
    public void Any_other_failure_shows_its_message()
    {
        ScriptLogin(Problem(HttpStatusCode.InternalServerError, "boom"));
        var cut = Open();
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input(DemoPassword);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("server error (500)", cut.Find("#signin-error").TextContent));
    }

    [Fact]
    public void While_the_request_runs_the_button_is_disabled_and_says_so_and_a_second_submit_does_nothing()
    {
        Gate = new TaskCompletionSource();
        ScriptLogin(new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = Open();
        cut.Find("#signin-email").Input(DemoEmail);
        cut.Find("#signin-password").Input(DemoPassword);

        cut.Find("form").Submit();

        var button = cut.Find("button[type=submit]");
        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("true", button.GetAttribute("aria-busy"));
        Assert.Equal("Signing in", button.TextContent);
        cut.Find("form").Submit();
        Assert.Equal(1, Requests.Count(r => r.Path == "/api/auth/login"));

        Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Navigation.Uri));
    }
}

public class OperatorActionsTests : OperatorPanelTestBase
{
    private static WorkOrderDetailDto Order(WorkOrderStatus status, params SerialNumberStatus[] serials) => new()
    {
        Id = Guid.Parse("3f2b8a52-1111-4a2b-9c3d-000000000001"), LotNumber = "LOT", Status = status, Quantity = serials.Length,
        SerialNumbers = serials.Select((s, i) => new SerialNumberDto { Id = Guid.NewGuid(), Serial = i.ToString("D10"), Status = s }).ToList()
    };

    private IRenderedComponent<OperatorActions> Render(WorkOrderDetailDto detail, Action? onChanged = null) =>
        Render<OperatorActions>(p => p
            .Add(c => c.Detail, detail)
            .Add(c => c.Counts, StatusCounts.From(detail.SerialNumbers))
            .Add(c => c.OnChanged, EventCallback.Factory.Create(this, () => onChanged?.Invoke())));

    private static string[] Enabled(IRenderedComponent<OperatorActions> cut) =>
        cut.FindAll(".operator-buttons button:not(.btn-locked)").Where(b => !b.HasAttribute("disabled")).Select(b => b.TextContent.Trim()).ToArray();

    [Theory]
    [InlineData(WorkOrderStatus.Created, new[] { "Print all" })]
    [InlineData(WorkOrderStatus.InProgress, new[] { "Print all" })]
    [InlineData(WorkOrderStatus.Completed, new string[0])]
    [InlineData(WorkOrderStatus.Cancelled, new string[0])]
    public void A_fresh_order_can_only_be_printed_and_a_closed_one_nothing(WorkOrderStatus status, string[] expected)
    {
        var cut = Render(Order(status, SerialNumberStatus.Generated, SerialNumberStatus.Generated));

        Assert.Equal(expected, Enabled(cut));
    }

    [Fact]
    public void Each_step_is_enabled_by_the_serials_that_wait_for_it()
    {
        Assert.Equal(["Verify all"], Enabled(Render(Order(WorkOrderStatus.InProgress, SerialNumberStatus.Printed))));
        Assert.Equal(["Aggregate"], Enabled(Render(Order(WorkOrderStatus.InProgress, SerialNumberStatus.Verified))));
        Assert.Equal(["Print all", "Verify all", "Aggregate"],
            Enabled(Render(Order(WorkOrderStatus.InProgress, SerialNumberStatus.Generated, SerialNumberStatus.Printed, SerialNumberStatus.Verified))));
        // Rejected serials wait for a manual check, not for a step of this row
        Assert.Empty(Enabled(Render(Order(WorkOrderStatus.InProgress, SerialNumberStatus.Rejected))));
        Assert.Empty(Enabled(Render(Order(WorkOrderStatus.InProgress, SerialNumberStatus.Aggregated))));
    }

    [Fact]
    public void Reset_stays_locked_with_the_reason_and_the_hint_follows_the_state()
    {
        var cut = Render(Order(WorkOrderStatus.Created, SerialNumberStatus.Generated));

        var locked = cut.Find(".btn-locked");
        Assert.Equal("Reset", locked.TextContent.Trim());
        Assert.True(locked.HasAttribute("disabled"));
        Assert.Equal("Reset needs the API key", locked.GetAttribute("title"));
        Assert.Contains("Run the steps in order", cut.Find(".locked-note").TextContent);
        Assert.EndsWith("Reset needs the API key.", cut.Find(".locked-note").TextContent);
        Assert.Contains("completed", Render(Order(WorkOrderStatus.Completed, SerialNumberStatus.Aggregated)).Find(".locked-note").TextContent);
        Assert.Contains("cancelled", Render(Order(WorkOrderStatus.Cancelled, SerialNumberStatus.Generated)).Find(".locked-note").TextContent);
        Assert.Contains("nothing left", Render(Order(WorkOrderStatus.Created, SerialNumberStatus.Aggregated)).Find(".locked-note").TextContent);
        Assert.Contains("aggregate to pack it", Render(Order(WorkOrderStatus.Created, SerialNumberStatus.Verified)).Find(".locked-note").TextContent);
        Assert.Equal("Work order actions", cut.Find("[role=group]").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task Print_all_calls_the_api_reports_what_happened_and_asks_the_screen_to_reload()
    {
        var changed = 0;
        var detail = Order(WorkOrderStatus.Created, SerialNumberStatus.Generated, SerialNumberStatus.Generated, SerialNumberStatus.Generated);
        Script = r => r.Path == $"/api/serialization/{detail.Id}/print" ? Json(new PrintBatchResult { Total = 3, Printed = 2, Failed = 1 }) : null;
        var cut = Render(detail, () => changed++);

        cut.Find("button:not(.btn-locked)").Click();

        await cut.WaitForAssertionAsync(() => Assert.Equal("Printed 2 of 3 serials; 1 failed and can be printed again.", cut.Find(".operator-result").TextContent));
        var request = Requests.Single(r => r.Method == "POST");
        Assert.Equal("1", request.PanelHeader);
        Assert.Equal(1, changed);
        Assert.Empty(cut.FindAll(".note"));
    }

    [Fact]
    public async Task Verify_all_and_aggregate_report_their_results_with_singular_and_plural()
    {
        var detail = Order(WorkOrderStatus.Created, SerialNumberStatus.Printed, SerialNumberStatus.Verified);
        Script = r => r.Path switch
        {
            var p when p.EndsWith("/verify") => Json(new VerifyBatchResult { Total = 1, Verified = 1 }),
            var p when p.EndsWith("/aggregate") => Json(new AggregationResultDto { TotalSerials = 1, TotalBoxes = 1, TotalPallets = 1 }),
            _ => null
        };
        var cut = Render(detail);

        cut.FindAll("button").Single(b => b.TextContent == "Verify all").Click();
        await cut.WaitForAssertionAsync(() => Assert.Equal("Verified 1 of 1 serial.", cut.Find(".operator-result").TextContent));

        cut.FindAll("button").Single(b => b.TextContent == "Aggregate").Click();
        await cut.WaitForAssertionAsync(() => Assert.Equal("Packed 1 serial into 1 box and 1 pallet.", cut.Find(".operator-result").TextContent));
    }

    [Fact]
    public async Task A_rejection_count_and_plural_boxes_are_spelled_out()
    {
        var detail = Order(WorkOrderStatus.Created, SerialNumberStatus.Printed, SerialNumberStatus.Verified);
        Script = r => r.Path switch
        {
            var p when p.EndsWith("/verify") => Json(new VerifyBatchResult { Total = 5, Verified = 4, Rejected = 1 }),
            var p when p.EndsWith("/aggregate") => Json(new AggregationResultDto { TotalSerials = 4, TotalBoxes = 2, TotalPallets = 2 }),
            _ => null
        };
        var cut = Render(detail);

        cut.FindAll("button").Single(b => b.TextContent == "Verify all").Click();
        await cut.WaitForAssertionAsync(() => Assert.Equal("Verified 4 of 5 serials; the camera rejected 1.", cut.Find(".operator-result").TextContent));
        cut.FindAll("button").Single(b => b.TextContent == "Aggregate").Click();
        await cut.WaitForAssertionAsync(() => Assert.Equal("Packed 4 serials into 2 boxes and 2 pallets.", cut.Find(".operator-result").TextContent));
    }

    [Fact]
    public void While_a_step_runs_every_button_is_disabled_and_the_running_one_says_so()
    {
        Gate = new TaskCompletionSource();
        var detail = Order(WorkOrderStatus.Created, SerialNumberStatus.Generated, SerialNumberStatus.Printed, SerialNumberStatus.Verified);
        Script = r => r.Path.EndsWith("/print") ? Json(new PrintBatchResult { Total = 1, Printed = 1 }) : null;
        var cut = Render(detail);

        cut.FindAll("button").Single(b => b.TextContent == "Print all").Click();

        var buttons = cut.FindAll(".operator-buttons button");
        Assert.All(buttons, b => Assert.True(b.HasAttribute("disabled")));
        var running = buttons.Single(b => b.TextContent == "Printing...");
        Assert.Equal("true", running.GetAttribute("aria-busy"));
        Assert.Equal(1, Requests.Count(r => r.Method == "POST"));

        Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Equal("Print all", cut.Find(".operator-buttons button").TextContent));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "No verified serial numbers found for aggregation. Print and verify the serials first.")]
    [InlineData(HttpStatusCode.TooManyRequests, "Too many requests from this address. Wait for the time given in the Retry-After header and try again.")]
    [InlineData(HttpStatusCode.NotFound, "Work order not found")]
    [InlineData(HttpStatusCode.Forbidden, "This action needs the API key.")]
    public async Task The_problem_detail_of_a_refused_step_is_shown_inline_and_the_screen_is_not_reloaded(HttpStatusCode status, string detail)
    {
        var changed = 0;
        Script = r => r.Method == "POST" ? Problem(status, detail) : null;
        var cut = Render(Order(WorkOrderStatus.Created, SerialNumberStatus.Verified), () => changed++);

        cut.FindAll("button").Single(b => b.TextContent == "Aggregate").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains(detail, cut.Find(".note").TextContent));
        Assert.Equal("alert", cut.Find(".note").GetAttribute("role"));
        Assert.Equal(0, changed);
        Assert.Empty(cut.FindAll(".operator-result"));
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
        Assert.Contains("Aggregate", Enabled(cut)); // can be tried again
    }

    [Fact]
    public async Task A_network_failure_is_shown_as_unreachable()
    {
        Script = r => throw new HttpRequestException("offline");
        var cut = Render(Order(WorkOrderStatus.Created, SerialNumberStatus.Generated));

        cut.Find("button:not(.btn-locked)").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("could not be reached", cut.Find(".note").TextContent));
    }

    [Fact]
    public async Task An_ended_session_signs_the_panel_out_instead_of_showing_a_problem()
    {
        await SignedInAsync();
        Script = r => r.Method == "POST" ? Problem(HttpStatusCode.Unauthorized, "A valid API key is required.") : null;
        var cut = Render(Order(WorkOrderStatus.Created, SerialNumberStatus.Generated));

        cut.Find("button:not(.btn-locked)").Click();

        await cut.WaitForAssertionAsync(() => Assert.True(Session.Expired));
        Assert.False(Session.SignedIn);
        Assert.Empty(cut.FindAll(".note"));
    }
}

public class SignedOutWorkOrderActionsTests : OperatorPanelTestBase
{
    [Fact]
    public void With_sign_in_available_the_note_offers_the_sign_in_page()
    {
        var cut = Render<WorkOrderActions>(p => p.Add(c => c.SignInHref, "sign-in?returnUrl=%2Fwork-orders%2Fx"));

        var link = cut.Find(".locked-note a");
        Assert.Equal("Sign in to run the workflow", link.TextContent);
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2Fx", link.GetAttribute("href"));
        Assert.Equal("Sign in to run the workflow; reset needs an API key.", cut.Find(".locked-note").TextContent);
        Assert.Equal(["Print all", "Verify all", "Aggregate", "Reset"], cut.FindAll("button").Select(b => b.TextContent.Trim()));
        Assert.All(cut.FindAll("button"), b => Assert.True(b.HasAttribute("disabled")));
    }

    [Fact]
    public void Without_sign_in_the_note_is_the_old_one()
    {
        var cut = Render<WorkOrderActions>();

        Assert.Empty(cut.FindAll(".locked-note a"));
        Assert.Equal("Write actions need an API key; visitors are read-only.", cut.Find(".locked-note").TextContent);
    }

    [Fact]
    public void A_locked_group_without_its_own_note_stays_quiet_even_with_a_sign_in_link()
    {
        var cut = Render<LockedActions>(p => p.Add(c => c.GroupLabel, "x").Add(c => c.Labels, ["Edit"]).Add(c => c.Verbs, "edit")
            .Add(c => c.ShowNote, false).Add(c => c.SignInHref, "sign-in"));

        Assert.Empty(cut.FindAll(".locked-note"));
    }
}

public class NewWorkOrderPageTests : OperatorPanelTestBase
{
    private static readonly ProductDto Tablets = new() { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Name = "Example Tablets 20 mg", GTIN = "00614141123452" };
    private static readonly ProductDto Syrup = new() { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), Name = "Example Syrup", GTIN = "00614141123469" };

    public NewWorkOrderPageTests() => Products = [Tablets, Syrup];

    private async Task<IRenderedComponent<NewWorkOrder>> OpenSignedInAsync()
    {
        await SignedInAsync();
        Navigation.NavigateTo("/work-orders/new");
        var cut = Render<NewWorkOrder>();
        cut.WaitForState(() => cut.FindAll(".skeleton").Count == 0);
        return cut;
    }

    private static void Fill(IRenderedComponent<NewWorkOrder> cut, string product = "11111111-1111-1111-1111-111111111111", string lot = "NP-2027-01", string quantity = "24")
    {
        cut.Find("#wo-product").Change(product);
        cut.Find("#wo-lot").Input(lot);
        cut.Find("#wo-quantity").Input(quantity);
        cut.Find("#wo-expiry").Input("2028-06-30");
        cut.Find("#wo-start").Input("5000");
        cut.Find("#wo-box").Input("6");
        cut.Find("#wo-pallet").Input("4");
    }

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in_with_a_way_back_to_the_form()
    {
        await Session.LoadAsync();
        Navigation.NavigateTo("/work-orders/new");

        var cut = Render<NewWorkOrder>();

        Assert.Empty(cut.FindAll("form"));
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2Fnew", cut.Find("a.btn-primary").GetAttribute("href"));
        Assert.DoesNotContain(Requests, r => r.Path == "/api/products");
    }

    [Fact]
    public void Without_sign_in_on_the_deployment_there_is_no_sign_in_link()
    {
        Meta = new MetaDto { Version = "2.0.0" };
        Navigation.NavigateTo("/work-orders/new");

        var cut = Render<NewWorkOrder>();

        Assert.Empty(cut.FindAll("a.btn-primary"));
        Assert.Contains("API key", cut.Find(".lede").TextContent);
    }

    [Fact]
    public async Task The_form_has_a_labelled_control_per_field_with_the_products_from_the_api_and_sensible_defaults()
    {
        var cut = await OpenSignedInAsync();

        Assert.Equal("New work order", cut.Find("h1").TextContent);
        foreach (var (id, label) in new[]
                 {
                     ("wo-product", "Product"), ("wo-lot", "Lot number"), ("wo-quantity", "Quantity"), ("wo-expiry", "Expiry date"),
                     ("wo-start", "First serial number"), ("wo-box", "Units per box"), ("wo-pallet", "Boxes per pallet")
                 })
            Assert.Equal(label, cut.Find($"label[for={id}]").TextContent);

        Assert.Equal(["Choose a product", "Example Tablets 20 mg (00614141123452)", "Example Syrup (00614141123469)"],
            cut.FindAll("#wo-product option").Select(o => o.TextContent));
        Assert.Equal("date", cut.Find("#wo-expiry").GetAttribute("type"));
        Assert.Equal("10000", cut.Find("#wo-quantity").GetAttribute("max"));
        Assert.Equal("20", cut.Find("#wo-lot").GetAttribute("maxlength"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", cut.Find("#wo-expiry").GetAttribute("value")!);
        Assert.True(int.Parse(cut.Find("#wo-start").GetAttribute("value")!) >= 100_000);
        Assert.Equal("Create work order", cut.Find("button[type=submit]").TextContent);
        Assert.Equal("work-orders", cut.Find("a.btn").GetAttribute("href"));
    }

    [Fact]
    public async Task A_single_product_is_preselected()
    {
        Products = [Tablets];

        var cut = await OpenSignedInAsync();

        Assert.Equal(Tablets.Id.ToString(), cut.Find("#wo-product").GetAttribute("value") ?? cut.Find("#wo-product option[selected]").GetAttribute("value"));
    }

    [Fact]
    public void The_suggested_serial_start_is_in_the_free_looking_range()
    {
        Assert.All(Enumerable.Range(0, 200), _ =>
        {
            var start = NewWorkOrder_Suggest();
            Assert.InRange(start, 100_000, 899_000);
            Assert.Equal(0, start % 1000);
        });
    }

    private static int NewWorkOrder_Suggest() =>
        (int)typeof(NewWorkOrder).GetMethod("SuggestSerialStart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [Random.Shared])!;

    [Fact]
    public async Task An_incomplete_form_is_not_sent_shows_every_error_next_to_its_field_and_focuses_the_first()
    {
        var cut = await OpenSignedInAsync();
        cut.Find("#wo-lot").Input("");
        cut.Find("#wo-quantity").Input("0");

        cut.Find("form").Submit();

        Assert.DoesNotContain(Requests, r => r.Method == "POST");
        Assert.Equal("Choose a product.", cut.Find("#wo-product-error").TextContent);
        Assert.Equal("Enter a lot number.", cut.Find("#wo-lot-error").TextContent);
        Assert.Contains("1 to 10,000", cut.Find("#wo-quantity-error").TextContent);
        Assert.Equal("true", cut.Find("#wo-product").GetAttribute("aria-invalid"));
        Assert.Contains("wo-lot-error", cut.Find("#wo-lot").GetAttribute("aria-describedby"));
        Assert.Contains("wo-lot-hint", cut.Find("#wo-lot").GetAttribute("aria-describedby"));
        Assert.Null(cut.Find("#wo-box").GetAttribute("aria-invalid"));
        var focus = JSInterop.Invocations.Single(i => i.Identifier == "trackflow.focusById");
        Assert.Equal("wo-product", focus.Arguments[0]);
    }

    [Fact]
    public async Task A_valid_form_creates_the_work_order_and_opens_it()
    {
        var created = new WorkOrderDto { Id = Guid.Parse("33333333-3333-3333-3333-333333333333") };
        Script = r => r is { Method: "POST", Path: "/api/workorders" } ? Json(created, HttpStatusCode.Created) : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.EndsWith("/work-orders/33333333-3333-3333-3333-333333333333", Navigation.Uri));
        var post = Requests.Single(r => r.Method == "POST");
        Assert.Equal("1", post.PanelHeader);
        using var body = JsonDocument.Parse(post.Body);
        var root = body.RootElement;
        Assert.Equal(Tablets.Id.ToString(), root.GetProperty("productId").GetString());
        Assert.Equal("NP-2027-01", root.GetProperty("lotNumber").GetString());
        Assert.Equal(24, root.GetProperty("quantity").GetInt32());
        Assert.Equal("2028-06-30", root.GetProperty("expiryDate").GetString());
        Assert.Equal(5000, root.GetProperty("serialStart").GetInt32());
        Assert.Equal(6, root.GetProperty("boxCapacity").GetInt32());
        Assert.Equal(4, root.GetProperty("palletCapacity").GetInt32());
    }

    [Fact]
    public async Task While_the_request_runs_the_button_is_disabled_and_a_second_submit_is_ignored()
    {
        Gate = new TaskCompletionSource();
        Script = r => r.Method == "POST" ? Json(new WorkOrderDto { Id = Guid.NewGuid() }, HttpStatusCode.Created) : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();
        cut.Find("form").Submit();

        var button = cut.Find("button[type=submit]");
        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("Creating", button.TextContent);
        Assert.Equal(1, Requests.Count(r => r.Method == "POST"));
        Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Contains("/work-orders/", Navigation.Uri));
    }

    [Fact]
    public async Task The_servers_complaint_about_a_field_lands_under_that_field_and_the_form_keeps_its_values()
    {
        Script = r => r.Method == "POST" ? Problem(HttpStatusCode.BadRequest, "Quantity must be at most 200") : null;
        var cut = await OpenSignedInAsync();
        Fill(cut, quantity: "500");

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.Equal("Quantity must be at most 200", cut.Find("#wo-quantity-error").TextContent));
        Assert.Equal("500", cut.Find("#wo-quantity").GetAttribute("value"));
        Assert.Equal("NP-2027-01", cut.Find("#wo-lot").GetAttribute("value"));
        Assert.Equal("http://localhost/work-orders/new", Navigation.Uri);
        Assert.Contains("See the fields below", cut.Find("#form-general").TextContent);
        Assert.Equal("wo-quantity", JSInterop.Invocations.Last(i => i.Identifier == "trackflow.focusById").Arguments[0]);
        Assert.Null(cut.Find("button[type=submit]").GetAttribute("disabled"));
    }

    [Fact]
    public async Task An_overlapping_serial_range_lands_on_the_first_serial_field()
    {
        Script = r => r.Method == "POST"
            ? Problem(HttpStatusCode.Conflict, "Serial range 0000005000-0000005023 overlaps serial numbers already used or reserved for this GTIN. Choose a different serial start.")
            : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.Contains("overlaps serial numbers", cut.Find("#wo-start-error").TextContent));
    }

    [Fact]
    public async Task Binding_errors_of_the_api_are_sorted_onto_the_fields_from_the_errors_map()
    {
        Script = r => r.Method == "POST"
            ? Problem(HttpStatusCode.BadRequest, "The request is invalid. See 'errors' for the details.",
                new Dictionary<string, string[]> { ["$.expiryDate"] = ["The JSON value could not be converted to System.DateOnly."] })
            : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.Contains("could not be converted", cut.Find("#wo-expiry-error").TextContent));
    }

    [Fact]
    public async Task A_refusal_that_belongs_to_no_field_is_one_message_above_the_form_and_takes_the_focus()
    {
        Script = r => r.Method == "POST" ? Problem(HttpStatusCode.Conflict, "The limit of 60 work orders is reached. Delete a work order before creating another.") : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.StartsWith("The limit of 60 work orders", cut.Find("#form-general").TextContent));
        Assert.Empty(cut.FindAll(".field-error"));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "trackflow.focusById");
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
    }

    [Fact]
    public async Task A_rate_limited_create_says_so()
    {
        Script = r => r.Method == "POST" ? Problem(HttpStatusCode.TooManyRequests, "Too many requests from this address.") : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.Contains("Too many requests", cut.Find("#form-general").TextContent));
    }

    [Fact]
    public async Task A_network_failure_while_creating_is_one_message()
    {
        Script = r => r.Method == "POST" ? throw new HttpRequestException("offline") : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.Contains("could not be reached", cut.Find("#form-general").TextContent));
    }

    [Fact]
    public async Task An_ended_session_while_creating_signs_the_panel_out()
    {
        Script = r => r.Method == "POST" ? Problem(HttpStatusCode.Unauthorized, "A valid API key is required.") : null;
        var cut = await OpenSignedInAsync();
        Fill(cut);

        cut.Find("form").Submit();

        await cut.WaitForAssertionAsync(() => Assert.True(Session.Expired));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("form"))); // the page falls back to the sign-in prompt
    }

    [Fact]
    public async Task Products_that_cannot_be_loaded_show_an_error_with_retry()
    {
        await SignedInAsync();
        var fail = true;
        Script = r => fail && r.Path == "/api/products" ? Problem(HttpStatusCode.InternalServerError, "boom") : null;
        Navigation.NavigateTo("/work-orders/new");

        var cut = Render<NewWorkOrder>();

        cut.WaitForAssertion(() => Assert.Contains("The products could not be loaded", cut.Find(".notice h2").TextContent));
        Assert.Empty(cut.FindAll("form"));

        fail = false;
        cut.Find(".notice button").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("form")));
    }

    [Fact]
    public async Task Unreachable_products_say_the_api_is_not_reachable()
    {
        await SignedInAsync();
        Script = r => r.Path == "/api/products" ? throw new HttpRequestException("offline") : null;
        Navigation.NavigateTo("/work-orders/new");

        var cut = Render<NewWorkOrder>();

        cut.WaitForAssertion(() => Assert.Equal("API not reachable", cut.Find(".notice h2").TextContent));
    }
}

public class WorkOrderListSignInTests : OperatorPanelTestBase
{
    public WorkOrderListSignInTests()
    {
        Script = r => r.Path switch
        {
            "/api/workorders" => Json(new List<WorkOrderDto>()),
            "/api/stats" => Json(new StatsDto()),
            _ => null
        };
    }

    [Fact]
    public async Task A_signed_in_operator_gets_a_new_work_order_button()
    {
        await SignedInAsync();

        var cut = Render<WorkOrders>();

        var button = cut.Find(".page-head a.btn-primary");
        Assert.Equal("New work order", button.TextContent);
        Assert.Equal("work-orders/new", button.GetAttribute("href"));
    }

    [Fact]
    public async Task A_visitor_gets_a_quiet_link_to_sign_in_that_returns_to_the_form()
    {
        await Session.LoadAsync();

        var cut = Render<WorkOrders>();

        var link = cut.Find(".page-head a");
        Assert.Equal("Sign in to create a work order", link.TextContent);
        Assert.Equal("sign-in?returnUrl=%2Fwork-orders%2Fnew", link.GetAttribute("href"));
        Assert.DoesNotContain("btn", link.ClassList);
    }

    [Fact]
    public void Without_sign_in_on_the_deployment_the_list_has_no_extra_control()
    {
        Meta = new MetaDto { Version = "2.0.0" };

        var cut = Render<WorkOrders>();

        Assert.Empty(cut.FindAll(".page-head a"));
        Assert.Equal("Work orders", cut.Find("h1").TextContent);
    }

    [Fact]
    public async Task The_button_follows_a_sign_out()
    {
        await SignedInAsync();
        var cut = Render<WorkOrders>();
        Assert.NotEmpty(cut.FindAll(".page-head a.btn-primary"));

        await cut.InvokeAsync(Session.SignOutAsync);

        cut.WaitForAssertion(() => Assert.Equal("Sign in to create a work order", cut.Find(".page-head a").TextContent));
    }
}

public class StartPageTests : OperatorPanelTestBase
{
    private static readonly Guid Featured = Guid.Parse("3f2b8a52-1111-4a2b-9c3d-000000000001");

    public StartPageTests()
    {
        Script = r => r.Path == "/api/workorders"
            ? Json(new[] { new WorkOrderDto { Id = Featured, LotNumber = "L1", Status = WorkOrderStatus.Completed } })
            : null;
    }

    private IRenderedComponent<Home> Open()
    {
        var cut = Render<Home>();
        cut.WaitForState(() => !Navigation.Uri.EndsWith("localhost/") || cut.FindAll(".skeleton").Count == 0);
        return cut;
    }

    [Fact]
    public void An_anonymous_visitor_of_a_deployment_with_sign_in_is_sent_to_the_sign_in_page_without_a_return_address()
    {
        Open();

        Assert.Equal("http://localhost/sign-in", Navigation.Uri);
        Assert.DoesNotContain(Requests, r => r.Path == "/api/workorders"); // the work order is not even asked for
    }

    [Fact]
    public async Task A_signed_in_visitor_gets_the_featured_work_order()
    {
        await SignedInAsync();

        Open();

        Assert.Equal($"http://localhost/work-orders/{Featured}", Navigation.Uri);
    }

    [Fact]
    public void A_deployment_without_sign_in_opens_the_featured_work_order()
    {
        Meta = new MetaDto { Version = "2.0.0" };

        Open();

        Assert.Equal($"http://localhost/work-orders/{Featured}", Navigation.Uri);
    }

    [Fact]
    public void A_visitor_who_chose_to_browse_gets_the_featured_work_order()
    {
        JSInterop.Setup<bool>("trackflow.isBrowsing").SetResult(true);

        Open();

        Assert.Equal($"http://localhost/work-orders/{Featured}", Navigation.Uri);
    }

    [Fact]
    public void Nothing_is_redirected_before_the_session_is_known()
    {
        var gate = MetaGate = new TaskCompletionSource();

        var cut = Render<Home>();

        Assert.Equal("http://localhost/", Navigation.Uri);
        Assert.Single(cut.FindAll(".skeleton"));
        gate.SetResult();
        cut.WaitForAssertion(() => Assert.Equal("http://localhost/sign-in", Navigation.Uri));
    }

    [Fact]
    public void An_empty_deployment_still_says_so_to_a_visitor_who_may_look()
    {
        JSInterop.Setup<bool>("trackflow.isBrowsing").SetResult(true);
        Script = r => r.Path == "/api/workorders" ? Json(Array.Empty<WorkOrderDto>()) : null;

        var cut = Open();

        Assert.Equal("No work orders yet", cut.Find("h1").TextContent);
    }
}

public class BrowseWithoutSigningInTests : OperatorPanelTestBase
{
    private IRenderedComponent<SignIn> Open()
    {
        Navigation.NavigateTo("/sign-in");
        var cut = Render<SignIn>();
        cut.WaitForState(() => cut.FindAll(".skeleton").Count == 0);
        return cut;
    }

    [Fact]
    public void The_sign_in_page_offers_a_quiet_read_only_way_in()
    {
        var cut = Open();

        var link = cut.Find(".signin-browse button.link");
        Assert.Equal("Browse without signing in", link.TextContent);
        Assert.Contains("Read-only", cut.Find(".signin-browse .signin-note").TextContent);
    }

    [Fact]
    public void Choosing_it_remembers_the_choice_for_the_tab_and_goes_to_the_start_page()
    {
        var cut = Open();

        cut.Find(".signin-browse button.link").Click();

        Assert.Single(JSInterop.Invocations, i => i.Identifier == "trackflow.setBrowsing");
        Assert.Equal("http://localhost/", Navigation.Uri);
    }

    [Fact]
    public async Task The_choice_holds_for_the_rest_of_the_page_even_where_storage_is_blocked()
    {
        var choice = Services.GetRequiredService<BrowseChoice>();
        Assert.False(await choice.IsBrowsingAsync());

        await choice.ChooseAsync(); // loose JS answers nothing, as a blocked storage would

        Assert.True(await choice.IsBrowsingAsync());
    }

    [Fact]
    public void The_link_is_not_offered_where_there_is_no_sign_in_to_skip()
    {
        Meta = new MetaDto { Version = "2.0.0" };

        var cut = Open();

        Assert.Empty(cut.FindAll(".signin-browse"));
    }
}
