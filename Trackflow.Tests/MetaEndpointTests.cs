using System.Net;
using System.Text.Json;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>GET /api/meta: version, demo mode, next reset and write protection, open to everyone.</summary>
public class MetaEndpointTests
{
    [Fact]
    public async Task WithAKeyConfigured_IsOpenWithoutTheKey_AndSaysWritesAreProtected()
    {
        using var factory = new ConfiguredApiFactory();
        using var client = factory.CreateApiClient(withKey: false);

        var response = await client.GetAsync("/api/meta");

        var meta = await response.ExpectAsync<MetaDto>(HttpStatusCode.OK);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(meta.WriteProtected);
        Assert.False(meta.Demo);
        Assert.Null(meta.NextResetAt);
        Assert.False(string.IsNullOrWhiteSpace(meta.Version));
        Assert.DoesNotContain('+', meta.Version);
        // The version is defined once (Directory.Build.props) and read from the assembly: the test follows it instead of pinning a number
        var assembly = typeof(Program).Assembly.GetName().Version!;
        Assert.Equal(new Version(assembly.Major, assembly.Minor, assembly.Build), Version.Parse(meta.Version));
        Assert.True(Version.Parse(meta.Version) >= new Version(2, 0, 0));
        Assert.DoesNotContain(ConfiguredApiFactory.ApiKey, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WithoutAKey_SaysWritesAreNotProtected()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var meta = await client.GetJsonAsync<MetaDto>("/api/meta");

        Assert.False(meta!.WriteProtected);
        Assert.False(meta.Demo);
    }

    [Fact]
    public async Task InDemoMode_NamesTheNextScheduledReset()
    {
        // The fake clock reads 2026-12-21 10:00 UTC; the default reset hour is 03:00 UTC
        using var factory = new ConfiguredApiFactory(new() { ["Demo:Enabled"] = "true" });
        using var client = factory.CreateApiClient(withKey: false);

        var meta = await client.GetJsonAsync<MetaDto>("/api/meta");

        Assert.True(meta!.Demo);
        Assert.True(meta.WriteProtected);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero), meta.NextResetAt);
    }

    [Fact]
    public async Task InDemoMode_FollowsTheConfiguredResetHour_AndMovesWithTheClock()
    {
        using var factory = new ConfiguredApiFactory(new() { ["Demo:Enabled"] = "true", ["Demo:ResetHourUtc"] = "12" });
        using var client = factory.CreateApiClient(withKey: false);

        Assert.Equal(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero), (await client.GetJsonAsync<MetaDto>("/api/meta"))!.NextResetAt);

        factory.Time.Advance(TimeSpan.FromHours(3));

        Assert.Equal(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero), (await client.GetJsonAsync<MetaDto>("/api/meta"))!.NextResetAt);
    }

    [Fact]
    public void InDemoMode_ResetTimeIsNullWhenTheResetIsDisabled_OnSqlServerWithoutRelease()
    {
        var options = new Trackflow.API.Hosting.DatabaseOptions { Provider = "SqlServer" };
        var demo = new Trackflow.API.Hosting.DemoOptions { Enabled = true };
        var controller = new Trackflow.API.Controllers.MetaController(
            Microsoft.Extensions.Options.Options.Create(new Trackflow.API.Authentication.ApiKeyOptions { ApiKey = "k" }),
            new FixedServices(demo, options), new Microsoft.Extensions.Time.Testing.FakeTimeProvider());

        var meta = ((Microsoft.AspNetCore.Mvc.OkObjectResult)controller.Get().Result!).Value as MetaDto;

        Assert.True(meta!.Demo);
        Assert.Null(meta.NextResetAt);
    }

    [Fact]
    public async Task Meta_IsDescribedInTheOpenApiDocument_WithoutSecurity()
    {
        using var factory = new ApiFactory("a-key", "Production");
        using var client = factory.CreateClient();

        var doc = await client.GetJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var get = doc.GetProperty("paths").GetProperty("/api/meta").GetProperty("get");
        Assert.StartsWith("Describes this deployment", get.GetProperty("summary").GetString());
        Assert.False(get.TryGetProperty("security", out _));
        Assert.True(doc.GetProperty("components").GetProperty("schemas").TryGetProperty("MetaDto", out _));
    }

    private sealed class FixedServices(params object[] services) : IServiceProvider
    {
        public object? GetService(Type serviceType) => services.FirstOrDefault(serviceType.IsInstanceOfType);
    }
}
