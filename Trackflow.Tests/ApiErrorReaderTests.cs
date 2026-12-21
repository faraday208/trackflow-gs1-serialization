using System.Net;
using System.Text;
using Trackflow.Shared.Http;

namespace Trackflow.Tests;

/// <summary>
/// The WinForms client turns every error answer into an <see cref="ApiException"/> with <see cref="ApiErrorReader"/>.
/// The reader lives in Trackflow.Shared, so it is tested here without the Windows-only client.
/// </summary>
public class ApiErrorReaderTests
{
    private static HttpResponseMessage Answer(HttpStatusCode status, string? body, string mediaType = "application/problem+json")
    {
        var response = new HttpResponseMessage(status);
        if (body is not null)
            response.Content = new StringContent(body, Encoding.UTF8, mediaType);
        return response;
    }

    [Fact]
    public async Task ProblemJson_WithDetail_CarriesStatusTitleAndDetail_AndTheDetailIsTheMessage()
    {
        using var response = Answer(HttpStatusCode.Conflict,
            """{"type":"about:blank","title":"Conflict","status":409,"detail":"A customer with this GLN already exists."}""");

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Conflict", exception.Title);
        Assert.Equal("A customer with this GLN already exists.", exception.Detail);
        Assert.Equal("A customer with this GLN already exists.", exception.Message);
        Assert.Empty(exception.Errors);
    }

    [Fact]
    public async Task ProblemJson_WithFieldErrors_ListsEveryFieldMessage()
    {
        using var response = Answer(HttpStatusCode.BadRequest, """
            {"title":"One or more validation errors occurred.","status":400,"detail":"The request is not valid.",
             "errors":{"gln":["GLN must be 13 digits.","GLN check digit is wrong."],"companyName":["The CompanyName field is required."]}}
            """);

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(["GLN must be 13 digits.", "GLN check digit is wrong."], exception.Errors["gln"]);
        Assert.Equal(["The CompanyName field is required."], exception.Errors["companyName"]);
        Assert.Equal(
            "The request is not valid.\n- gln: GLN must be 13 digits.\n- gln: GLN check digit is wrong.\n- companyName: The CompanyName field is required.",
            exception.Message);
    }

    [Fact]
    public async Task ProblemJson_WithoutDetail_FallsBackToTheTitle()
    {
        using var response = Answer(HttpStatusCode.NotFound, """{"title":"Not Found","status":404}""");

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Null(exception.Detail);
        Assert.Equal("Not Found", exception.Message);
    }

    [Theory]
    [InlineData("<html><body>502 Bad Gateway</body></html>", "text/html")]
    [InlineData("plain text", "text/plain")]
    [InlineData("{ this is not json", "application/json")]
    [InlineData("[1,2,3]", "application/json")]
    [InlineData("\"just a string\"", "application/json")]
    public async Task NonProblemBody_GivesTheStatusFallback(string body, string mediaType)
    {
        using var response = Answer(HttpStatusCode.BadGateway, body, mediaType);

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.Null(exception.Title);
        Assert.Null(exception.Detail);
        Assert.Equal("The server answered 502 BadGateway.", exception.Message);
    }

    [Fact]
    public async Task EmptyBody_GivesTheStatusFallback()
    {
        using var response = Answer(HttpStatusCode.InternalServerError, null);

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal("The server answered 500 InternalServerError.", exception.Message);
    }

    [Fact]
    public async Task Unauthorized_WithProblemJson_ShowsTheServersDetail()
    {
        using var response = Answer(HttpStatusCode.Unauthorized,
            """{"title":"Unauthorized","status":401,"detail":"Missing or invalid API key."}""");

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Equal("Missing or invalid API key.", exception.Message);
    }

    [Fact]
    public async Task Unauthorized_WithoutBody_NamesTheApiKey()
    {
        using var response = Answer(HttpStatusCode.Unauthorized, null);

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Contains("API key", exception.Message);
    }

    [Fact]
    public async Task ErrorsMember_OfAnUnexpectedShape_IsIgnoredWithoutFailing()
    {
        using var response = Answer(HttpStatusCode.BadRequest,
            """{"title":"Bad Request","status":400,"detail":"Nope.","errors":{"a":7,"b":["ok",3],"c":"single"}}""");

        var exception = await ApiErrorReader.ToExceptionAsync(response);

        Assert.Equal(new[] { "b", "c" }, exception.Errors.Keys.OrderBy(k => k));
        Assert.Equal(["ok"], exception.Errors["b"]);
        Assert.Equal(["single"], exception.Errors["c"]);
    }

    [Fact]
    public async Task EnsureSuccess_DoesNothingForSuccess_AndThrowsForAnError()
    {
        using var ok = Answer(HttpStatusCode.Created, """{"id":1}""", "application/json");
        await ApiErrorReader.EnsureSuccessAsync(ok);

        using var failed = Answer(HttpStatusCode.NotFound, """{"title":"Not Found","status":404,"detail":"Customer not found."}""");
        var exception = await Assert.ThrowsAsync<ApiException>(() => ApiErrorReader.EnsureSuccessAsync(failed));
        Assert.Equal("Customer not found.", exception.Message);
    }

    [Fact]
    public async Task TheReader_ParsesTheRealApiAnswers()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        using var missing = await client.GetAsync($"/api/customers/{Guid.NewGuid()}");
        var notFound = await ApiErrorReader.ToExceptionAsync(missing);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(notFound.Detail));

        using var invalid = await client.PostAsync("/api/customers",
            new StringContent("""{"description":"no company name, no gln"}""", Encoding.UTF8, "application/json"));
        var badRequest = await ApiErrorReader.ToExceptionAsync(invalid);
        Assert.Equal(HttpStatusCode.BadRequest, badRequest.StatusCode);
        Assert.NotEmpty(badRequest.Errors);
    }
}
