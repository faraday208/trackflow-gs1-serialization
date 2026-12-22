using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Trackflow.API.Authentication;

public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-Api-Key";
}

/// <summary>
/// Authenticates a request by comparing the <c>X-Api-Key</c> header with the configured key.
/// A missing header yields no result; a wrong, empty or repeated header fails. Both end in the same generic 401.
/// The key and the supplied value are never logged.
/// </summary>
public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly ApiKeyOptions _keyOptions;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptions<ApiKeyOptions> keyOptions)
        : base(options, logger, encoder)
    {
        _keyOptions = keyOptions.Value;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Authentication disabled (Development without a key): there is nothing to check
        if (!_keyOptions.IsConfigured)
            return Task.FromResult(AuthenticateResult.NoResult());

        if (!Request.Headers.TryGetValue(ApiKeyDefaults.HeaderName, out var supplied))
            return Task.FromResult(AuthenticateResult.NoResult());

        if (supplied.Count != 1 || !ApiKeyComparer.Matches(_keyOptions.ApiKey!, supplied[0]))
        {
            Logger.LogWarning("API key rejected for {Method} {Path}", Request.Method, Request.Path);
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "api-key-client")], Scheme.Name);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = ApiKeyDefaults.Scheme;
        await Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Unauthorized",
                Detail = $"A valid API key is required. Send it in the {ApiKeyDefaults.HeaderName} header."
            },
            options: null,
            contentType: "application/problem+json",
            Context.RequestAborted);
    }
}

public static class ApiKeyComparer
{
    /// <summary>
    /// Constant-time comparison. Both values are hashed first, so the comparison always covers 32 bytes
    /// and neither the content nor the length of the expected key influences how long it takes.
    /// </summary>
    public static bool Matches(string expected, string? supplied)
    {
        if (string.IsNullOrEmpty(supplied))
            return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
    }
}

/// <summary>
/// The default (fallback) policy: every endpoint without its own authorization metadata needs a valid API key,
/// except for safe methods (GET, HEAD, OPTIONS), which are read-only by HTTP semantics. A new write endpoint is
/// therefore protected without anyone having to remember an attribute; an endpoint that must stay open for
/// a write method has to say so explicitly with <c>[AllowAnonymous]</c>.
/// </summary>
public sealed class ApiKeyRequirement : IAuthorizationRequirement;

public sealed class ApiKeyAuthorizationHandler : AuthorizationHandler<ApiKeyRequirement>
{
    private readonly ApiKeyOptions _keyOptions;

    public ApiKeyAuthorizationHandler(IOptions<ApiKeyOptions> keyOptions)
    {
        _keyOptions = keyOptions.Value;
    }

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ApiKeyRequirement requirement)
    {
        var safeMethod = context.Resource is HttpContext http &&
                         (HttpMethods.IsGet(http.Request.Method) ||
                          HttpMethods.IsHead(http.Request.Method) ||
                          HttpMethods.IsOptions(http.Request.Method));

        // Only the API key counts here: a signed-in demo operator is authenticated too, but may not do key-only writes
        if (safeMethod || !_keyOptions.IsConfigured || context.User.HasIdentity(ApiKeyDefaults.Scheme))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
