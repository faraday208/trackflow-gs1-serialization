namespace Trackflow.Shared.Http;

/// <summary>
/// The header every write request of the panel carries. A request that authenticates with the session cookie must send it
/// (a plain cross-site form post cannot set a custom header, so it works as the CSRF check); requests with the API key do not need it.
/// </summary>
public static class PanelRequest
{
    public const string HeaderName = "X-Trackflow-Panel";
    public const string HeaderValue = "1";
}
