using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Trackflow.Tests;

/// <summary>
/// Hosts the real API in the Production environment on a real SQLite database file (the demo's setup), configured through
/// the same keys as the deployment (<c>Database:Provider</c>, <c>Demo:*</c>, <c>RateLimit:*</c>, ...). Unlike
/// <see cref="ApiFactory"/> it keeps Program's own database registration, so connections are real and concurrent.
/// The clock is a <see cref="FakeTimeProvider"/>; the peer address of a request is set with the
/// <c>X-Test-Remote-Ip</c> header (TestServer has none; the default is a public documentation address).
/// </summary>
public sealed class ConfiguredApiFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "test-api-key-not-a-secret";
    public const string RemoteIpHeader = "X-Test-Remote-Ip";

    private readonly Dictionary<string, string?> _settings;

    public string DatabaseDirectory { get; } = Path.Combine(Path.GetTempPath(), "trackflow-tests-" + Guid.NewGuid().ToString("N"));
    public string DatabasePath => Path.Combine(DatabaseDirectory, "trackflow.db");
    public FakeTimeProvider Time { get; }

    public ConfiguredApiFactory(Dictionary<string, string?>? settings = null, FakeTimeProvider? time = null)
    {
        _settings = settings ?? new Dictionary<string, string?>();
        Time = time ?? new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        // Outside Development the host does not read the manifest of the referenced Trackflow.Web project on its own; the panel is served from it
        builder.UseStaticWebAssets();
        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={DatabasePath}",
            ["Auth:ApiKey"] = ApiKey
        };
        foreach (var (key, value) in _settings)
            settings[key] = value;
        foreach (var (key, value) in settings)
            builder.UseSetting(key, value);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
            services.AddTransient<IStartupFilter, RemoteIpStartupFilter>();
        });
    }

    /// <summary>A client that sends the API key and appears to come from <paramref name="remoteIp"/>.</summary>
    public HttpClient CreateApiClient(string? remoteIp = null, bool withKey = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (withKey)
            client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        if (remoteIp is not null)
            client.DefaultRequestHeaders.Add(RemoteIpHeader, remoteIp);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(DatabaseDirectory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a leftover temp directory is harmless
        }
    }

    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue(RemoteIpHeader, out var ip)
                    ? IPAddress.Parse(ip!)
                    : IPAddress.Parse("203.0.113.9");
                await nextMiddleware();
            });
            next(app);
        };
    }
}
