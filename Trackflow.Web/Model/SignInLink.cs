namespace Trackflow.Web.Model;

/// <summary>The address of the sign-in page and the rule for where it may send the visitor back to.</summary>
public static class SignInLink
{
    public const string Page = "sign-in";

    /// <summary>Where a visitor lands after signing in when nothing (valid) says otherwise: the start page, which opens the featured work order.</summary>
    public const string DefaultReturn = "/";

    /// <summary>The sign-in page, asking to come back to <paramref name="returnPath"/> (a path of this panel, with a leading slash).</summary>
    public static string To(string returnPath) => $"{Page}?returnUrl={Uri.EscapeDataString(returnPath)}";

    /// <summary>Turns the address the router reports (<c>ToBaseRelativePath</c>, no leading slash) into a return path.</summary>
    public static string ReturnPathOf(string baseRelativePath) => "/" + baseRelativePath.TrimStart('/');

    /// <summary>
    /// Only a path inside this panel may be returned to: one slash, then anything but another slash or a backslash
    /// (<c>//host</c> and <c>/\host</c> are addresses of another site), no control characters, and not the sign-in page itself.
    /// Everything else (absolute addresses, <c>javascript:</c>, protocol-relative, empty) gives <see cref="DefaultReturn"/>.
    /// </summary>
    public static string Sanitize(string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl) || returnUrl.Length > 2048)
            return DefaultReturn;
        if (returnUrl[0] != '/' || (returnUrl.Length > 1 && returnUrl[1] is '/' or '\\'))
            return DefaultReturn;
        if (returnUrl.Any(char.IsControl) || returnUrl.Contains('\\'))
            return DefaultReturn;

        var path = returnUrl.Split('?', '#')[0];
        return path.TrimEnd('/').Equals("/" + Page, StringComparison.OrdinalIgnoreCase) ? DefaultReturn : returnUrl;
    }
}
