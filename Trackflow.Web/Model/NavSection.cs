namespace Trackflow.Web.Model;

/// <summary>Which top-bar section an address belongs to, so a nested address (<c>products/{id}</c>) still marks its section.</summary>
public static class NavSection
{
    /// <param name="relativePath">The address relative to the base, as <c>NavigationManager.ToBaseRelativePath</c> returns it (query and fragment allowed).</param>
    /// <param name="section">First segment of the section, e.g. <c>work-orders</c>.</param>
    public static bool IsCurrent(string relativePath, string section)
    {
        var end = relativePath.IndexOfAny(['?', '#']);
        var path = (end < 0 ? relativePath : relativePath[..end]).Trim('/');
        return path.Equals(section, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(section + "/", StringComparison.OrdinalIgnoreCase);
    }
}
