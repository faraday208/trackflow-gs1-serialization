using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Trackflow.API.Hosting;

/// <summary>
/// Client address behind a reverse proxy or the Cloudflare Tunnel.
///
/// What arrives: cloudflared connects to the origin from the host (loopback, or the Docker bridge gateway when the
/// port is published from a container) and passes on the headers Cloudflare's edge added: <c>CF-Connecting-IP</c> (the
/// connecting client; Cloudflare overwrites any value the client sent), <c>X-Forwarded-For</c> (Cloudflare appends the
/// connecting client to whatever the client sent) and <c>X-Forwarded-Proto</c>. Cloudflare documents all three.
///
/// Choice: the built-in forwarded headers middleware, limited to <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c>,
/// with a forward limit of 1 (it takes the rightmost, i.e. last-appended, entry of a list, so a value the client
/// prepended is ignored), and only for requests whose direct peer is loopback or private. <c>CF-Connecting-IP</c> can be
/// selected instead with <c>Proxy:ForwardedForHeader</c>; it holds one address and is overwritten at the edge.
///
/// Spoofing: the trust boundary is the network position of the peer, not the header. Anything that can reach the
/// port from a private address can choose its own client address, so the demo binds the port to 127.0.0.1 and only
/// cloudflared talks to it. If the port were reachable from the internet (or a LAN with untrusted hosts) the client
/// address would be forgeable and the rate limits bypassable; hence the option is off by default.
/// </summary>
public static class ProxyHeaders
{
    private static readonly Microsoft.AspNetCore.HttpOverrides.IPNetwork[] TrustedNetworks =
    [
        new(IPAddress.Parse("127.0.0.0"), 8),
        new(IPAddress.IPv6Loopback, 128),
        new(IPAddress.Parse("10.0.0.0"), 8),
        new(IPAddress.Parse("172.16.0.0"), 12),
        new(IPAddress.Parse("192.168.0.0"), 16),
        new(IPAddress.Parse("fc00::"), 7),
        new(IPAddress.Parse("fe80::"), 10)
    ];

    public static void AddTrackflowForwardedHeaders(this IServiceCollection services, ProxyOptions options)
    {
        if (!options.TrustForwardedHeaders)
            return;

        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardedForHeaderName = options.ForwardedForHeader.Trim();
            o.ForwardLimit = 1;
            o.KnownProxies.Clear();
            o.KnownNetworks.Clear();
            foreach (var network in TrustedNetworks)
                o.KnownNetworks.Add(network);
        });
    }

    public static IApplicationBuilder UseTrackflowForwardedHeaders(this IApplicationBuilder app, ProxyOptions options) =>
        options.TrustForwardedHeaders ? app.UseForwardedHeaders() : app;
}
