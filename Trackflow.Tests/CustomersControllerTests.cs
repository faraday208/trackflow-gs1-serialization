using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Trackflow.Shared.DTOs;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

public class CustomersControllerTests
{
    [Fact]
    public async Task List_ReturnsTheSeededCustomer_WithAllFields()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/customers");

        var customers = await response.ExpectAsync<List<CustomerDto>>(HttpStatusCode.OK);
        var seeded = Assert.Single(customers);
        Assert.Equal(SeedCustomerId, seeded.Id);
        Assert.Equal("Demo Company Ltd.", seeded.CompanyName);
        Assert.Equal("8690000000005", seeded.GLN);
        Assert.Equal("Demo customer", seeded.Description);
    }

    [Fact]
    public async Task Create_Returns201_WithLocationAndBody_AndTheCustomerCanBeFetched()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var gln = NewGln();

        var response = await client.PostAsJsonAsync("/api/customers",
            new CreateCustomerDto { CompanyName = "Acme", GLN = gln, Description = "first" });

        var created = await response.ExpectAsync<CustomerDto>(HttpStatusCode.Created);
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal("Acme", created.CompanyName);
        Assert.Equal(gln, created.GLN);
        Assert.Equal("first", created.Description);
        Assert.EndsWith($"/api/Customers/{created.Id}", response.Headers.Location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        var fetched = await client.GetFromJsonAsync<CustomerDto>(response.Headers.Location);
        Assert.Equal(created.Id, fetched!.Id);
        Assert.Equal(gln, fetched.GLN);
    }

    [Fact]
    public async Task GetById_Unknown_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/customers/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task GetById_NotAGuid_IsNotRouted()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/customers/abc")).StatusCode);
    }

    [Theory]
    [InlineData("1234567890123")]   // wrong check digit
    [InlineData("123")]             // too short
    [InlineData("")]
    [InlineData("86900000000AB")]   // not digits
    public async Task Create_WithInvalidGln_Is400_AndNothingIsStored(string gln)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "Bad", GLN = gln });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("GLN is invalid", await response.Content.ReadAsStringAsync());
        Assert.Single(await client.GetFromJsonAsync<List<CustomerDto>>("/api/customers") ?? []);
    }

    [Fact]
    public async Task Create_WithDuplicateGln_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/customers",
            new CreateCustomerDto { CompanyName = "Copy", GLN = "8690000000005" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A customer with this GLN already exists", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_WithMalformedJson_Is400_ProblemDetails()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        await AssertProblemAsync(await client.PostAsync("/api/customers", RawJson("{\"companyName\":")), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Update_ChangesFields_AndReturnsTheUpdatedCustomer()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client, "Before");
        var newGln = NewGln();

        var response = await client.PutAsJsonAsync($"/api/customers/{customer.Id}",
            new UpdateCustomerDto { CompanyName = "After", GLN = newGln, Description = "changed" });

        var updated = await response.ExpectAsync<CustomerDto>(HttpStatusCode.OK);
        Assert.Equal(customer.Id, updated.Id);
        Assert.Equal("After", updated.CompanyName);
        Assert.Equal(newGln, updated.GLN);
        var fetched = await client.GetFromJsonAsync<CustomerDto>($"/api/customers/{customer.Id}");
        Assert.Equal("After", fetched!.CompanyName);
        Assert.Equal("changed", fetched.Description);
    }

    [Fact]
    public async Task Update_Unknown_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync($"/api/customers/{Guid.NewGuid()}",
            new UpdateCustomerDto { CompanyName = "x", GLN = NewGln() });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Update_ToInvalidOrForeignGln_Is400_AndKeepsTheOldValue()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client);

        var invalid = await client.PutAsJsonAsync($"/api/customers/{customer.Id}",
            new UpdateCustomerDto { CompanyName = "x", GLN = "1234567890123" });
        var foreign = await client.PutAsJsonAsync($"/api/customers/{customer.Id}",
            new UpdateCustomerDto { CompanyName = "x", GLN = "8690000000005" });

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(customer.GLN, (await client.GetFromJsonAsync<CustomerDto>($"/api/customers/{customer.Id}"))!.GLN);
    }

    [Fact]
    public async Task Delete_ReturnsNoContent_ThenTheCustomerIsGone_AndASecondDeleteIs404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/customers/{customer.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/customers/{customer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/customers/{customer.Id}")).StatusCode);
    }

    [Fact]
    public async Task Delete_CustomerWithProducts_Is400_AndTheCustomerStays()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.DeleteAsync($"/api/customers/{SeedCustomerId}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("has products", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/customers/{SeedCustomerId}")).StatusCode);
    }

    [Fact]
    public async Task GenerateGln_ReturnsAValidGln_ThatCreateAccepts()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var body = await client.GetFromJsonAsync<JsonElement>("/api/customers/generate-gln");
        var gln = body.GetProperty("gln").GetString()!;

        Assert.Equal(13, gln.Length);
        Assert.All(gln, c => Assert.True(char.IsAsciiDigit(c)));
        var created = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "Generated", GLN = gln });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }
}
