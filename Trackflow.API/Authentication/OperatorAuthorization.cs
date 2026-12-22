using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using Trackflow.API.Hosting;
using Trackflow.Shared.Http;

namespace Trackflow.API.Authentication;

/// <summary>
/// The "operator" policy (<see cref="OperatorDefaults.Policy"/>): the request is allowed when it carries a valid API key,
/// OR when it comes from a signed-in demo operator. It is applied to exactly the steps of the line workflow:
/// create a work order, print, verify and aggregate/pack. Every other write keeps the plain API-key rule.
/// </summary>
public sealed class OperatorRequirement : IAuthorizationRequirement;

public sealed class OperatorAuthorizationHandler : AuthorizationHandler<OperatorRequirement>
{
    public const string MissingPanelHeaderMessage =
        $"A request that is authenticated by the session cookie must carry the {PanelRequest.HeaderName}: {PanelRequest.HeaderValue} header.";

    private readonly ApiKeyOptions _keyOptions;

    public OperatorAuthorizationHandler(IOptions<ApiKeyOptions> keyOptions) => _keyOptions = keyOptions.Value;

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OperatorRequirement requirement)
    {
        // Authentication switched off (Development without a key) or a valid API key: like every other write
        if (!_keyOptions.IsConfigured || context.User.HasIdentity(ApiKeyDefaults.Scheme))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        if (context.User.HasIdentity(OperatorDefaults.Scheme))
        {
            // The resource is the HttpContext when the authorization middleware runs the policy; anything else is not a request we can vouch for
            var csrfOk = context.Resource is HttpContext http
                         && (PanelRequestCheck.IsSafeMethod(http.Request) || PanelRequestCheck.HasHeader(http.Request));
            if (csrfOk)
                context.Succeed(requirement);
            else
                context.Fail(new AuthorizationFailureReason(this, MissingPanelHeaderMessage));
        }

        return Task.CompletedTask;
    }
}

public static class PrincipalExtensions
{
    /// <summary>True when one of the identities of the principal was authenticated by the given scheme.</summary>
    public static bool HasIdentity(this ClaimsPrincipal user, string scheme) =>
        user.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == scheme);
}

/// <summary>
/// Answers a failed authorization of an authenticated request (403) with problem details that say why, instead of letting every
/// authentication scheme write its own bare 403: a signed-in operator who tries a key-only action, or a cookie request
/// without the panel header. A request that is not authenticated at all (401) is handled by the framework as before.
/// </summary>
public sealed class OperatorAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    public const string KeyOnlyMessage =
        "This action needs the API key. Signing in as the demo operator only allows creating work orders, printing, verifying and packing.";

    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (!authorizeResult.Forbidden)
            return _default.HandleAsync(next, context, policy, authorizeResult);

        var reason = authorizeResult.AuthorizationFailure?.FailureReasons.FirstOrDefault()?.Message;
        return ProblemResponses.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", reason ?? KeyOnlyMessage);
    }
}
