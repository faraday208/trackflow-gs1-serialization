using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Trackflow.API.Authentication;

/// <summary>
/// Wires the demo operator sign-in: a cookie authentication scheme next to the API key, and the "operator" policy.
/// The policy always exists (the four workflow endpoints name it); without sign-in it simply behaves like the API-key rule.
/// </summary>
public static class OperatorSignInSetup
{
    public static void AddTrackflowAuthorization(this IServiceCollection services, AuthenticationBuilder authentication, OperatorSignIn signIn)
    {
        services.AddSingleton(signIn);
        services.AddSingleton<IAuthorizationHandler, OperatorAuthorizationHandler>();

        // Cookie requests are authenticated next to API-key requests; without sign-in the API key is the only scheme, as before
        string[] schemes = signIn.Available ? [ApiKeyDefaults.Scheme, OperatorDefaults.Scheme] : [ApiKeyDefaults.Scheme];

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(schemes).AddRequirements(new ApiKeyRequirement()).Build())
            .AddPolicy(OperatorDefaults.Policy, policy => policy
                .AddAuthenticationSchemes(schemes)
                .AddRequirements(new OperatorRequirement()));

        if (!signIn.Available)
            return;

        // Sessions: the cookie holds an opaque key, the ticket lives in OperatorSessionStore (memory only). The data protection
        // keys that protect the cookie are kept in memory as well: after a restart of the container every session is gone and
        // visitors sign in again. That is fine for a demo that resets every night, and it needs no writable volume (the demo
        // container's file system is read-only).
        services.TryAddSingleton<OperatorSessionStore>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, OperatorAuthorizationResultHandler>();

        authentication.AddCookie(OperatorDefaults.Scheme, options =>
        {
            options.Cookie.Name = OperatorDefaults.CookieName;
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            // The demo runs behind a TLS-terminating proxy that the forwarded headers describe; local development is plain http
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = OperatorDefaults.SessionLifetime;
            options.SlidingExpiration = false;

            // The API never redirects: it is the framework's login/denied redirect that is replaced. A 401 is written by the
            // API-key scheme (which every policy that uses this scheme lists as well), a 403 by OperatorAuthorizationResultHandler.
            options.Events.OnRedirectToLogin = _ => Task.CompletedTask;
            options.Events.OnRedirectToAccessDenied = _ => Task.CompletedTask;
        });
        services.AddOptions<CookieAuthenticationOptions>(OperatorDefaults.Scheme)
            .Configure<OperatorSessionStore, TimeProvider>((options, store, time) =>
            {
                options.SessionStore = store;
                options.TimeProvider = time;
                options.DataProtectionProvider = new EphemeralDataProtectionProvider();
            });
    }
}
