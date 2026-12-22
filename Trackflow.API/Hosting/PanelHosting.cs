using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Trackflow.API.Hosting;

/// <summary>
/// Serves the Blazor WebAssembly panel (<c>Trackflow.Web</c>) from the API application: the framework files, the static
/// files and the HTML shell for the panel's client-side routes (<c>/work-orders/{id}</c> and so on).
/// </summary>
public static class PanelHosting
{
    // Everything under these prefixes belongs to the API; an unknown address there must stay a 404 problem, not the panel
    private static readonly PathString[] ApiPrefixes = ["/api", "/swagger", "/health"];

    public static IApplicationBuilder UseTrackflowPanel(this IApplicationBuilder app)
    {
        app.UseBlazorFrameworkFiles();
        app.Use(async (context, next) =>
        {
            // An address that matches an endpoint is the API's (routing has run before this point); only the rest is the panel's
            if (context.GetEndpoint() is null && IsPanelRoute(context.Request))
                context.Request.Path = "/index.html";
            await next();
        });
        return app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = RequireRevalidation });
    }

    /// <summary>
    /// The panel's own files (HTML shell, <c>/js</c>, <c>/css</c>, the scoped stylesheet, the icon) carry no content hash in their
    /// names, so a shared cache (Cloudflare) that is left to its defaults serves the previous release for hours. They are sent with
    /// <c>no-cache</c>: a cache may keep them but must revalidate with the ETag (a 304 costs no body). A header that is already
    /// set is left alone (the framework files are sent with <c>no-cache</c> by the framework itself).
    /// </summary>
    private static void RequireRevalidation(StaticFileResponseContext context)
    {
        var headers = context.Context.Response.Headers;
        if (!headers.ContainsKey(HeaderNames.CacheControl))
            headers.CacheControl = "no-cache";
    }

    /// <summary>
    /// A GET or HEAD for the root or for an address without a file extension that the API does not own. Done as a rewrite
    /// in front of the static files (instead of a fallback endpoint) so that the shell is served outside the demo reset
    /// gate and the rate limiter, like the rest of the panel's files. Call it after <c>UseRouting</c>.
    /// </summary>
    internal static bool IsPanelRoute(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            return false;

        var path = request.Path;
        if (!path.HasValue || path.Value == "/")
            return true;

        if (ApiPrefixes.Any(prefix => path.StartsWithSegments(prefix)))
            return false;

        return !Path.HasExtension(path.Value);
    }
}
