using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

public class HealthAndGs1ControllerTests
{
    private sealed class StubCheck(HealthStatus status, Exception? exception = null) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthCheckResult(status, "stub check", exception));
    }

    /// <summary>Adds one extra check to the real pipeline so the non-healthy answers can be provoked.</summary>
    private static HttpClient ClientWithCheck(ApiFactory factory, HealthStatus status, string[] tags, Exception? exception = null) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddHealthChecks().Add(new HealthCheckRegistration("stub", _ => new StubCheck(status, exception), null, tags))))
            .CreateClient();

    // --- /api/health ---

    [Fact]
    public async Task Health_Healthy_Is200_WithBothChecks_ReadableByTheSharedDto()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var report = await (await client.GetAsync("/api/health")).ExpectAsync<HealthReportDto>(HttpStatusCode.OK);

        Assert.Equal("Healthy", report.Status);
        Assert.Equal(new[] { "api", "database" }, report.Checks.Select(c => c.Name).OrderBy(n => n));
        Assert.All(report.Checks, c => Assert.Equal("Healthy", c.Status));
        Assert.EndsWith("ms", report.TotalDuration);
        Assert.True(report.Timestamp > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal("API is running", report.Checks.Single(c => c.Name == "api").Description);
    }

    [Fact]
    public async Task HealthSubEndpoints_RunOnlyTheirOwnChecks()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var ready = await (await client.GetAsync("/api/health/ready")).ExpectAsync<HealthReportDto>(HttpStatusCode.OK);
        var live = await (await client.GetAsync("/api/health/live")).ExpectAsync<HealthReportDto>(HttpStatusCode.OK);
        var db = await (await client.GetAsync("/api/health/database")).ExpectAsync<HealthReportDto>(HttpStatusCode.OK);

        Assert.Equal(new[] { "api", "database" }, ready.Checks.Select(c => c.Name).OrderBy(n => n));
        Assert.Equal(new[] { "api" }, live.Checks.Select(c => c.Name));
        Assert.Equal(new[] { "database" }, db.Checks.Select(c => c.Name));
    }

    [Theory]
    [InlineData("/api/health", HealthStatus.Unhealthy)]
    [InlineData("/api/health", HealthStatus.Degraded)]
    [InlineData("/api/health/ready", HealthStatus.Unhealthy)]
    [InlineData("/api/health/database", HealthStatus.Unhealthy)]
    public async Task Health_WhenACheckIsNotHealthy_Is503_WithThatCheckInTheBody(string path, HealthStatus status)
    {
        using var factory = new ApiFactory(null);
        using var client = ClientWithCheck(factory, status, ["db", "ready", "api"]);

        var response = await client.GetAsync(path);

        var report = await response.ExpectAsync<HealthReportDto>(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(status.ToString(), report.Status);
        Assert.Equal(status.ToString(), report.Checks.Single(c => c.Name == "stub").Status);
    }

    [Fact]
    public async Task Liveness_StaysOk_EvenWhenOnlyTheDatabaseTaggedCheckFails()
    {
        using var factory = new ApiFactory(null);
        using var client = ClientWithCheck(factory, HealthStatus.Unhealthy, ["db"]);

        var response = await client.GetAsync("/api/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/health/database")).StatusCode);
    }

    [Fact]
    public async Task Health_NeverLeaksExceptionDetails()
    {
        using var factory = new ApiFactory(null);
        using var client = ClientWithCheck(factory, HealthStatus.Unhealthy, ["db", "ready", "api"],
            new InvalidOperationException("connection string Server=secret-host;Password=hunter2"));

        foreach (var path in new[] { "/api/health", "/health" })
        {
            var response = await client.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("See server logs", body);
            Assert.DoesNotContain("hunter2", body);
            Assert.DoesNotContain("secret-host", body);
        }
    }

    // --- /health (middleware endpoints) ---

    [Fact]
    public async Task HealthEndpoints_Return200_WithCamelCaseJson()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var all = await client.GetFromJsonAsync<JsonElement>("/health");
        var live = await client.GetFromJsonAsync<JsonElement>("/health/live");

        Assert.Equal("Healthy", all.GetProperty("status").GetString());
        Assert.Equal(2, all.GetProperty("checks").GetArrayLength());
        Assert.Equal(1, live.GetProperty("checks").GetArrayLength());
        Assert.Equal("api", live.GetProperty("checks")[0].GetProperty("name").GetString());
    }

    // --- /api/gs1/parse ---

    [Fact]
    public async Task Parse_BracketedElementString_Is200_WithEveryElementValid()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/gs1/parse",
            new ParseGS1Dto { Data = "(01)04006381333931(21)0000000001(17)280630(10)LOT2026A" });

        var result = await response.ExpectAsync<GS1ParseResult>(HttpStatusCode.OK);
        Assert.True(result.Valid);
        Assert.Equal(new[] { "01", "21", "17", "10" }, result.Elements.Select(e => e.Ai));
        Assert.Equal("04006381333931", result.Elements[0].Value);
        Assert.Equal("2028-06-30", result.Elements[2].Date);
        Assert.Equal("LOT2026A", result.Elements[3].Value);
        Assert.All(result.Elements, e => Assert.True(e.Valid));
    }

    [Fact]
    public async Task Parse_WrongCheckDigit_Is200_WithThatElementInvalid_AndTheOthersStillParsed()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var result = await (await client.PostAsJsonAsync("/api/gs1/parse",
            new ParseGS1Dto { Data = "(01)04006381333932(21)0000000001" })).ExpectAsync<GS1ParseResult>(HttpStatusCode.OK);

        Assert.False(result.Valid);
        var gtin = result.Elements.Single(e => e.Ai == "01");
        Assert.False(gtin.Valid);
        Assert.False(string.IsNullOrEmpty(gtin.Error));
        Assert.True(result.Elements.Single(e => e.Ai == "21").Valid);
    }

    [Fact]
    public async Task Parse_ScannerDataWithSymbologyIdentifierAndGroupSeparator_IsAccepted()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var raw = "]d2" + "0104006381333931" + "21SER1" + '\u001D' + "10LOT9";

        var result = await (await client.PostAsJsonAsync("/api/gs1/parse", new ParseGS1Dto { Data = raw })).ExpectAsync<GS1ParseResult>(HttpStatusCode.OK);

        Assert.True(result.Valid);
        Assert.Equal("SER1", result.Elements.Single(e => e.Ai == "21").Value);
        Assert.Equal("LOT9", result.Elements.Single(e => e.Ai == "10").Value);
    }

    [Theory]
    [InlineData("(99)12345")]   // AI that is not supported
    [InlineData("garbage")]     // no element structure
    [InlineData("")]
    public async Task Parse_UnknownAiOrBrokenStructure_Is400(string data)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/gs1/parse", new ParseGS1Dto { Data = data });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(await response.Content.ReadAsStringAsync()));
    }
}
