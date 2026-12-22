using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Trackflow.API.Authentication;
using Trackflow.API.Hosting;

namespace Trackflow.Tests;

public class OperatorSignInTests
{
    private static OperatorSignIn Available() => new(new DemoOptions
    {
        Enabled = true,
        Operator = new DemoOperatorOptions { Email = "  Operator@Trackflow.Example ", Password = "s3cret pass" }
    });

    [Fact]
    public void It_offers_the_account_only_with_demo_mode_and_both_values()
    {
        Assert.True(Available().Available);
        Assert.Equal("Operator@Trackflow.Example", Available().Email);
        Assert.Equal("s3cret pass", Available().Password);

        foreach (var demo in new[]
                 {
                     new DemoOptions { Enabled = false, Operator = new() { Email = "a@b.c", Password = "x" } },
                     new DemoOptions { Enabled = true },
                     new DemoOptions { Enabled = true, Operator = new() { Email = "a@b.c" } },
                     new DemoOptions { Enabled = true, Operator = new() { Password = "x" } },
                     new DemoOptions { Enabled = true, Operator = new() { Email = " ", Password = " " } }
                 })
        {
            var signIn = new OperatorSignIn(demo);
            Assert.False(signIn.Available);
            Assert.Null(signIn.Email);
            Assert.Null(signIn.Password);
            Assert.False(signIn.Matches("a@b.c", "x")); // never matches, not even the configured values
        }
    }

    [Theory]
    [InlineData("operator@trackflow.example", "s3cret pass", true)]
    [InlineData("  OPERATOR@TRACKFLOW.EXAMPLE\t", "s3cret pass", true)]
    [InlineData("operator@trackflow.example", "S3cret pass", false)]
    [InlineData("operator@trackflow.example", "s3cret pass ", false)]
    [InlineData("operator@trackflow.exampl", "s3cret pass", false)]
    [InlineData("other@trackflow.example", "other", false)]
    [InlineData("", "", false)]
    [InlineData(null, null, false)]
    public void Credentials_match_when_the_email_matches_ignoring_case_and_padding_and_the_password_exactly(string? email, string? password, bool expected)
    {
        Assert.Equal(expected, Available().Matches(email, password));
    }

    [Fact]
    public void Only_a_half_configured_account_is_reported_as_partly_configured()
    {
        Assert.True(new DemoOperatorOptions { Email = "a@b.c" }.IsPartlyConfigured);
        Assert.True(new DemoOperatorOptions { Password = "x" }.IsPartlyConfigured);
        Assert.False(new DemoOperatorOptions().IsPartlyConfigured);
        Assert.False(new DemoOperatorOptions { Email = "a@b.c", Password = "x" }.IsPartlyConfigured);
        Assert.False(new DemoOperatorOptions { Email = "a@b.c", Password = "x" }.IsPartlyConfigured);
    }

    [Fact]
    public void The_login_limit_must_be_at_least_one_when_the_limiter_is_on()
    {
        new RateLimitOptions { Enabled = true, LoginLimit = 1 }.Validate();
        new RateLimitOptions { Enabled = false, LoginLimit = 0 }.Validate();
        Assert.Equal(10, new RateLimitOptions().LoginLimit);
        Assert.Throws<InvalidOperationException>(() => new RateLimitOptions { Enabled = true, LoginLimit = 0 }.Validate());
    }
}

public class OperatorSessionStoreTests
{
    private static AuthenticationTicket Ticket(DateTimeOffset? expires = null, string name = "operator")
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], OperatorDefaults.Scheme));
        return new AuthenticationTicket(principal, new AuthenticationProperties { ExpiresUtc = expires }, OperatorDefaults.Scheme);
    }

    [Fact]
    public async Task A_stored_ticket_is_found_by_its_opaque_key_until_it_is_removed()
    {
        var store = new OperatorSessionStore(new FakeTimeProvider());
        var key = await store.StoreAsync(Ticket());
        var other = await store.StoreAsync(Ticket());

        Assert.Equal(48, key.Length);
        Assert.NotEqual(key, other);
        Assert.Equal("operator", (await store.RetrieveAsync(key))!.Principal.Identity!.Name);
        Assert.Null(await store.RetrieveAsync("missing"));

        await store.RemoveAsync(key);
        await store.RemoveAsync(key); // removing twice is harmless
        Assert.Null(await store.RetrieveAsync(key));
        Assert.NotNull(await store.RetrieveAsync(other));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task Renew_replaces_the_ticket_of_a_live_session_and_ignores_an_unknown_key()
    {
        var store = new OperatorSessionStore(new FakeTimeProvider());
        var key = await store.StoreAsync(Ticket(name: "first"));

        await store.RenewAsync(key, Ticket(name: "second"));
        await store.RenewAsync("missing", Ticket());

        Assert.Equal("second", (await store.RetrieveAsync(key))!.Principal.Identity!.Name);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task An_expired_ticket_is_gone_and_storing_clears_expired_ones()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        var store = new OperatorSessionStore(time);
        var short1 = await store.StoreAsync(Ticket(time.GetUtcNow().AddMinutes(10)));
        var short2 = await store.StoreAsync(Ticket(time.GetUtcNow().AddMinutes(10)));
        var forever = await store.StoreAsync(Ticket(expires: null)); // no expiry in the ticket: the cookie handler sets one, the store does not invent one

        time.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(await store.RetrieveAsync(short1)); // dropped when asked for
        Assert.Equal(2, store.Count);

        await store.StoreAsync(Ticket(time.GetUtcNow().AddHours(1))); // dropped when something else is stored
        Assert.Equal(2, store.Count);
        Assert.Null(await store.RetrieveAsync(short2));
        Assert.NotNull(await store.RetrieveAsync(forever));
    }

    [Fact]
    public async Task At_the_cap_the_oldest_session_makes_room()
    {
        var time = new FakeTimeProvider();
        var store = new OperatorSessionStore(time);
        var first = await store.StoreAsync(Ticket());
        for (var i = 1; i < OperatorSessionStore.MaxSessions; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await store.StoreAsync(Ticket());
        }
        Assert.Equal(OperatorSessionStore.MaxSessions, store.Count);

        time.Advance(TimeSpan.FromSeconds(1));
        var newest = await store.StoreAsync(Ticket());

        Assert.Equal(OperatorSessionStore.MaxSessions, store.Count);
        Assert.Null(await store.RetrieveAsync(first));
        Assert.NotNull(await store.RetrieveAsync(newest));
    }
}

public class OperatorAuthorizationHandlerTests
{
    private static ClaimsPrincipal Principal(params string[] schemes) =>
        new(schemes.Select(s => new ClaimsIdentity([new Claim(ClaimTypes.Name, s)], s)));

    private static HttpContext Request(string method, bool panelHeader)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        if (panelHeader)
            http.Request.Headers["X-Trackflow-Panel"] = "1";
        return http;
    }

    private static async Task<AuthorizationHandlerContext> RunAsync(bool keyConfigured, ClaimsPrincipal user, object? resource)
    {
        var handler = new OperatorAuthorizationHandler(Options.Create(new ApiKeyOptions { ApiKey = keyConfigured ? "k" : null }));
        var context = new AuthorizationHandlerContext([new OperatorRequirement()], user, resource);
        await handler.HandleAsync(context);
        return context;
    }

    [Fact]
    public async Task Without_a_configured_key_everything_passes_like_the_other_writes()
    {
        Assert.True((await RunAsync(false, new ClaimsPrincipal(new ClaimsIdentity()), Request("POST", false))).HasSucceeded);
    }

    [Fact]
    public async Task A_key_identity_passes_without_the_panel_header_even_next_to_a_session()
    {
        Assert.True((await RunAsync(true, Principal(ApiKeyDefaults.Scheme), Request("POST", false))).HasSucceeded);
        Assert.True((await RunAsync(true, Principal(OperatorDefaults.Scheme, ApiKeyDefaults.Scheme), Request("POST", false))).HasSucceeded);
    }

    [Fact]
    public async Task A_session_passes_with_the_panel_header_or_on_a_safe_method_and_fails_with_a_reason_otherwise()
    {
        Assert.True((await RunAsync(true, Principal(OperatorDefaults.Scheme), Request("POST", true))).HasSucceeded);
        Assert.True((await RunAsync(true, Principal(OperatorDefaults.Scheme), Request("GET", false))).HasSucceeded);

        var refused = await RunAsync(true, Principal(OperatorDefaults.Scheme), Request("POST", false));
        Assert.True(refused.HasFailed);
        Assert.Equal(OperatorAuthorizationHandler.MissingPanelHeaderMessage, refused.FailureReasons.Single().Message);

        var noRequest = await RunAsync(true, Principal(OperatorDefaults.Scheme), resource: null);
        Assert.True(noRequest.HasFailed);
    }

    [Fact]
    public async Task An_unauthenticated_or_foreign_identity_neither_passes_nor_gets_a_reason()
    {
        foreach (var user in new[] { new ClaimsPrincipal(new ClaimsIdentity()), Principal("SomethingElse") })
        {
            var context = await RunAsync(true, user, Request("POST", true));
            Assert.False(context.HasSucceeded);
            Assert.False(context.HasFailed);
        }
    }

    [Fact]
    public async Task The_key_rule_accepts_only_a_key_identity_so_a_session_cannot_do_key_only_writes()
    {
        var handler = new ApiKeyAuthorizationHandler(Options.Create(new ApiKeyOptions { ApiKey = "k" }));

        async Task<bool> Passes(ClaimsPrincipal user, string method)
        {
            var http = Request(method, true);
            var context = new AuthorizationHandlerContext([new ApiKeyRequirement()], user, http);
            await handler.HandleAsync(context);
            return context.HasSucceeded;
        }

        Assert.True(await Passes(Principal(ApiKeyDefaults.Scheme), "DELETE"));
        Assert.False(await Passes(Principal(OperatorDefaults.Scheme), "DELETE"));
        Assert.True(await Passes(Principal(OperatorDefaults.Scheme), "GET"));
    }
}

public class OperatorAuthorizationResultHandlerTests
{
    private static async Task<(int Status, string ContentType, JsonElement Body)> ForbidAsync(AuthorizationFailure? failure)
    {
        var http = new DefaultHttpContext();
        http.Response.Body = new MemoryStream();
        await new OperatorAuthorizationResultHandler().HandleAsync(
            _ => Task.CompletedTask, http, new AuthorizationPolicyBuilder().AddRequirements(new OperatorRequirement()).Build(), PolicyAuthorizationResult.Forbid(failure));
        http.Response.Body.Position = 0;
        return (http.Response.StatusCode, http.Response.ContentType!, JsonDocument.Parse(http.Response.Body).RootElement);
    }

    [Fact]
    public async Task A_forbidden_request_gets_problem_json_with_the_reason_of_the_failure()
    {
        var failure = AuthorizationFailure.Failed([new AuthorizationFailureReason(new OperatorAuthorizationHandler(Options.Create(new ApiKeyOptions())), "because")]);

        var (status, contentType, body) = await ForbidAsync(failure);

        Assert.Equal(403, status);
        Assert.StartsWith("application/problem+json", contentType);
        Assert.Equal("because", body.GetProperty("detail").GetString());
        Assert.Equal(403, body.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Without_a_reason_the_message_says_the_action_needs_the_key()
    {
        foreach (var failure in new[] { null, AuthorizationFailure.Failed([new ApiKeyRequirement()]) })
        {
            var (status, _, body) = await ForbidAsync(failure);
            Assert.Equal(403, status);
            Assert.Equal(OperatorAuthorizationResultHandler.KeyOnlyMessage, body.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task A_request_that_is_allowed_goes_on_to_the_next_middleware()
    {
        var http = new DefaultHttpContext();
        var called = false;

        await new OperatorAuthorizationResultHandler().HandleAsync(
            _ => { called = true; return Task.CompletedTask; }, http, new AuthorizationPolicyBuilder().AddRequirements(new OperatorRequirement()).Build(), PolicyAuthorizationResult.Success());

        Assert.True(called);
    }
}

public class PanelRequestCheckTests
{
    private static HttpRequest Request(string method, params string[] values)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        if (values.Length > 0)
            http.Request.Headers["X-Trackflow-Panel"] = values;
        return http.Request;
    }

    [Theory]
    [InlineData("GET", true)]
    [InlineData("HEAD", true)]
    [InlineData("OPTIONS", true)]
    [InlineData("POST", false)]
    [InlineData("PUT", false)]
    [InlineData("DELETE", false)]
    public void Safe_methods_are_the_read_only_ones(string method, bool safe) => Assert.Equal(safe, PanelRequestCheck.IsSafeMethod(Request(method)));

    [Fact]
    public void The_header_counts_only_as_exactly_one_value_of_1()
    {
        Assert.True(PanelRequestCheck.HasHeader(Request("POST", "1")));
        Assert.False(PanelRequestCheck.HasHeader(Request("POST")));
        Assert.False(PanelRequestCheck.HasHeader(Request("POST", "0")));
        Assert.False(PanelRequestCheck.HasHeader(Request("POST", "true")));
        Assert.False(PanelRequestCheck.HasHeader(Request("POST", "1", "1")));
        Assert.False(PanelRequestCheck.HasHeader(Request("POST", "1 ")));
    }
}

public class OperatorOpenApiTransformerUnitTests
{
    private static OperatorSignIn SignIn(bool available) => new(new DemoOptions
    {
        Enabled = available, Operator = new DemoOperatorOptions { Email = "a@b.c", Password = "x" }
    });

    private static Microsoft.AspNetCore.OpenApi.OpenApiDocumentTransformerContext DocumentContext() => new()
    {
        DocumentName = "v1",
        DescriptionGroups = [],
        ApplicationServices = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection())
    };

    private static Microsoft.AspNetCore.OpenApi.OpenApiOperationTransformerContext OperationContext(Microsoft.OpenApi.OpenApiDocument document, params object[] metadata) => new()
    {
        DocumentName = "v1",
        Description = new Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription
        {
            ActionDescriptor = new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor { EndpointMetadata = metadata }
        },
        ApplicationServices = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection())
    };

    [Fact]
    public async Task The_cookie_scheme_is_added_to_a_document_that_has_no_components_yet_and_the_other_schemes_stay()
    {
        var document = new Microsoft.OpenApi.OpenApiDocument();
        await new OperatorSignInDocumentTransformer(SignIn(true)).TransformAsync(document, DocumentContext(), default);
        Assert.Contains(OperatorSignInDocumentTransformer.SchemeName, document.Components!.SecuritySchemes!.Keys);

        // A document that already has schemes keeps them
        var other = new Microsoft.OpenApi.OpenApiDocument
        {
            Components = new Microsoft.OpenApi.OpenApiComponents
            {
                SecuritySchemes = new Dictionary<string, Microsoft.OpenApi.IOpenApiSecurityScheme> { ["ApiKey"] = new Microsoft.OpenApi.OpenApiSecurityScheme() }
            }
        };
        await new OperatorSignInDocumentTransformer(SignIn(true)).TransformAsync(other, DocumentContext(), default);
        Assert.Equal(["ApiKey", OperatorSignInDocumentTransformer.SchemeName], other.Components.SecuritySchemes.Keys);
    }

    [Fact]
    public async Task Without_sign_in_only_the_auth_paths_are_removed_from_the_document()
    {
        var document = new Microsoft.OpenApi.OpenApiDocument
        {
            Paths = new Microsoft.OpenApi.OpenApiPaths
            {
                ["/api/auth/login"] = new Microsoft.OpenApi.OpenApiPathItem(),
                ["/api/Auth/session"] = new Microsoft.OpenApi.OpenApiPathItem(),
                ["/api/workorders"] = new Microsoft.OpenApi.OpenApiPathItem()
            }
        };

        await new OperatorSignInDocumentTransformer(SignIn(false)).TransformAsync(document, DocumentContext(), default);

        Assert.Equal(["/api/workorders"], document.Paths.Keys);
        Assert.Null(document.Components);
    }

    [Fact]
    public async Task The_cookie_requirement_is_added_only_to_operator_policy_operations_and_only_with_sign_in()
    {
        var document = new Microsoft.OpenApi.OpenApiDocument();
        var operatorMetadata = new Microsoft.AspNetCore.Authorization.AuthorizeAttribute(OperatorDefaults.Policy);
        var otherMetadata = new Microsoft.AspNetCore.Authorization.AuthorizeAttribute("Something");

        var fresh = new Microsoft.OpenApi.OpenApiOperation(); // no Security list yet
        await new OperatorOperationTransformer(SignIn(true)).TransformAsync(fresh, OperationContext(document, operatorMetadata), default);
        Assert.Single(fresh.Security!);

        var withKey = new Microsoft.OpenApi.OpenApiOperation { Security = [new Microsoft.OpenApi.OpenApiSecurityRequirement()] };
        await new OperatorOperationTransformer(SignIn(true)).TransformAsync(withKey, OperationContext(document, operatorMetadata), default);
        Assert.Equal(2, withKey.Security.Count);

        var keyOnly = new Microsoft.OpenApi.OpenApiOperation();
        await new OperatorOperationTransformer(SignIn(true)).TransformAsync(keyOnly, OperationContext(document, otherMetadata), default);
        Assert.Null(keyOnly.Security);

        var disabled = new Microsoft.OpenApi.OpenApiOperation();
        await new OperatorOperationTransformer(SignIn(false)).TransformAsync(disabled, OperationContext(document, operatorMetadata), default);
        Assert.Null(disabled.Security);
    }
}
