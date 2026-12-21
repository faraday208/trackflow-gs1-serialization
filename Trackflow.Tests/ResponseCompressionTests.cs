using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Trackflow.Tests;

/// <summary>
/// The API's JSON, problem details and SVG answers are compressed when the client asks for it (also over HTTPS, see Program for why
/// that is acceptable). The panel's static files are left alone: the Blazor files are stored compressed already.
/// </summary>
public class ResponseCompressionTests
{
    private static HttpRequestMessage Get(string url, string acceptEncoding)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        return request;
    }

    [Theory]
    [InlineData("br", "br")]
    [InlineData("gzip", "gzip")]
    [InlineData("gzip, br", "br")]
    public async Task The_work_order_detail_is_compressed_for_a_client_that_accepts_it(string accept, string expected)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await ApiTestHelpers.CreateWorkOrderAsync(client, ApiTestHelpers.SeedProduct1Id, quantity: 50);
        var plain = await client.GetByteArrayAsync($"/api/workorders/{wo.Id}/detail");

        using var response = await client.SendAsync(Get($"/api/workorders/{wo.Id}/detail", accept));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Assert.Single(response.Content.Headers.ContentEncoding));
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        var compressed = await response.Content.ReadAsByteArrayAsync();
        Assert.True(compressed.Length < plain.Length / 2, $"{compressed.Length} bytes compressed, {plain.Length} plain");

        await using var stream = expected == "br"
            ? new BrotliStream(new MemoryStream(compressed), CompressionMode.Decompress)
            : (Stream)new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var restored = new MemoryStream();
        await stream.CopyToAsync(restored);
        Assert.Equal(plain, restored.ToArray());
        Assert.Equal(wo.Id, JsonDocument.Parse(restored.ToArray()).RootElement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Without_Accept_Encoding_the_answer_is_sent_as_it_is()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/workorders");

        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task Problem_details_are_compressed_too()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(Get($"/api/workorders/{Guid.NewGuid()}/detail", "br"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("br", Assert.Single(response.Content.Headers.ContentEncoding));
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/css/app.css")]
    [InlineData("/js/panel.js")]
    [InlineData("/_framework/blazor.webassembly.js")]
    public async Task The_panels_static_files_still_work_and_are_not_compressed_a_second_time(string path)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.SendAsync(Get(path, "br, gzip"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // the middleware leaves these to the static file middleware, which serves a stored compressed file with its own encoding or none
        Assert.True(response.Content.Headers.ContentEncoding.Count <= 1);
        if (response.Content.Headers.ContentEncoding.Count == 0)
            Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
    }
}
