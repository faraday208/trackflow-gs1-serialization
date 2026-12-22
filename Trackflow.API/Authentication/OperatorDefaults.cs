namespace Trackflow.API.Authentication;

public static class OperatorDefaults
{
    /// <summary>Authentication scheme of the session cookie.</summary>
    public const string Scheme = "Operator";

    /// <summary>Authorization policy: a valid API key OR a signed-in operator.</summary>
    public const string Policy = "Operator";

    public const string CookieName = "trackflow.session";

    public const string Role = "operator";

    /// <summary>How long a session lasts. Fixed, not sliding: it ends this long after sign-in, whatever the visitor does.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
}
