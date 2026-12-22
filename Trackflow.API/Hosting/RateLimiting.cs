using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Trackflow.API.Hosting;

/// <summary>
/// Per-client-IP rate limiting with the built-in ASP.NET Core rate limiter, as chained fixed-window limiters:
/// a general one (every method), a stricter one for write methods (everything but GET, HEAD, OPTIONS) and the strictest
/// for sign-in attempts (<c>POST /api/auth/login</c>). A request must pass all that apply. Health endpoints are exempt so that probes never use up a client's budget and never get a 429.
/// Rejected requests answer 429 with an <c>application/problem+json</c> body and a Retry-After header.
/// Requests rejected for a missing or wrong API key (401) count too, which slows down key guessing.
/// </summary>
public static class RateLimiting
{
    public static void AddTrackflowRateLimiting(this IServiceCollection services, RateLimitOptions options)
    {
        if (!options.Enabled)
            return;

        var window = TimeSpan.FromSeconds(options.WindowSeconds);

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    !IsLogin(context)
                        ? RateLimitPartition.GetNoLimiter("login-not-applicable")
                        : RateLimitPartition.GetFixedWindowLimiter(
                            "login:" + ClientKey(context), _ => Window(options.LoginLimit, window))),
                PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    IsExempt(context) || !IsWrite(context)
                        ? RateLimitPartition.GetNoLimiter("writes-not-applicable")
                        : RateLimitPartition.GetFixedWindowLimiter(
                            "write:" + ClientKey(context), _ => Window(options.WriteLimit, window))),
                PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    IsExempt(context)
                        ? RateLimitPartition.GetNoLimiter("exempt")
                        : RateLimitPartition.GetFixedWindowLimiter(
                            "any:" + ClientKey(context), _ => Window(options.PermitLimit, window))));

            limiter.OnRejected = async (rejected, cancellationToken) =>
            {
                var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : window;
                await ProblemResponses.WriteAsync(
                    rejected.HttpContext,
                    StatusCodes.Status429TooManyRequests,
                    "Too Many Requests",
                    "Too many requests from this address. Wait for the time given in the Retry-After header and try again.",
                    retryAfter);
            };
        });
    }

    public static IApplicationBuilder UseTrackflowRateLimiting(this IApplicationBuilder app, RateLimitOptions options) =>
        options.Enabled ? app.UseRateLimiter() : app;

    private static FixedWindowRateLimiterOptions Window(int permits, TimeSpan window) => new()
    {
        PermitLimit = permits,
        Window = window,
        QueueLimit = 0,
        AutoReplenishment = true
    };

    private static bool IsExempt(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/health");

    private static bool IsLogin(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method)
        // Routing also matches a trailing slash, so "/api/auth/login/" must draw on the same budget
        && (context.Request.Path.Equals(LoginPath, StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.Equals(LoginPath + "/", StringComparison.OrdinalIgnoreCase));

    /// <summary>The sign-in endpoint, which has its own (stricter) limit.</summary>
    public const string LoginPath = "/api/auth/login";

    private static bool IsWrite(HttpContext context) =>
        !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)
          || HttpMethods.IsOptions(context.Request.Method));

    private static string ClientKey(HttpContext context) => ClientKey(context.Connection.RemoteIpAddress);

    /// <summary>
    /// The partition key of a client: the IPv4 address, or the /64 network of an IPv6 address (a single subscriber
    /// usually owns a whole /64, so per-address limits would be trivial to dodge).
    /// </summary>
    public static string ClientKey(IPAddress? address)
    {
        if (address is null)
            return "unknown";

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
