using System.Reflection;

namespace Trackflow.API.Hosting;

/// <summary>
/// The version of the application, defined once as <c>Version</c> in <c>Directory.Build.props</c>. <c>/api/meta</c> and the
/// OpenAPI document report it.
/// </summary>
public static class ApplicationVersion
{
    /// <summary>Informational version without the build metadata (the "+commit" suffix the SDK appends).</summary>
    public static string Current { get; } =
        (typeof(ApplicationVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ApplicationVersion).Assembly.GetName().Version?.ToString() ?? "unknown").Split('+')[0];
}
