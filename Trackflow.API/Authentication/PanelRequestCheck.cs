using Trackflow.Shared.Http;

namespace Trackflow.API.Authentication;

/// <summary>The CSRF check of cookie-authenticated requests: a custom header that a cross-site form post cannot send.</summary>
public static class PanelRequestCheck
{
    public static bool IsSafeMethod(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method);

    /// <summary>True when the request carries exactly one <c>X-Trackflow-Panel: 1</c>.</summary>
    public static bool HasHeader(HttpRequest request) =>
        request.Headers.TryGetValue(PanelRequest.HeaderName, out var values)
        && values.Count == 1
        && values[0] == PanelRequest.HeaderValue;
}
