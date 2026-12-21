using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

/// <summary>
/// The guarantees that matter on SQLite, proven over real concurrent HTTP requests on a database file (every request has
/// its own connection, unlike the single-connection in-memory tests): unique values, parent locks, SSCC allocation, and
/// the answers when the database is locked. The same scenarios run against SQL Server in scripts/race-check.sh.
/// </summary>
public class SqliteConcurrencyTests
{
    private const int Rounds = 25;

    private static void AssertNoServerError(IEnumerable<HttpResponseMessage> responses)
    {
        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"unexpected {(int)r.StatusCode}"));
    }

    [Fact]
    public async Task ConcurrentDuplicateGln_ExactlyOneWins()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient();
        var all = new List<HttpResponseMessage>();

        for (var i = 0; i < Rounds; i++)
        {
            var gln = ApiTestHelpers.NewGln();
            var pair = await Task.WhenAll(Enumerable.Range(0, 4).Select(n => Task.Run(() =>
                client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = $"dup-{i}-{n}", GLN = gln }))));
            all.AddRange(pair);

            Assert.Equal(1, pair.Count(r => r.StatusCode == HttpStatusCode.Created));
            Assert.Equal(3, pair.Count(r => r.StatusCode == HttpStatusCode.BadRequest));
        }

        AssertNoServerError(all);
    }

    [Fact]
    public async Task DeleteParentAgainstCreateChild_NeverLeavesAnOrphan()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient();
        var all = new List<HttpResponseMessage>();

        for (var i = 0; i < Rounds; i++)
        {
            // customer delete against product create
            var customer = await ApiTestHelpers.CreateCustomerAsync(client, $"race-{i}");
            var results = await Task.WhenAll(
                Task.Run(() => client.DeleteAsync($"/api/customers/{customer.Id}")),
                Task.Run(() => client.PostAsJsonAsync("/api/products",
                    new CreateProductDto { CustomerId = customer.Id, GTIN = ApiTestHelpers.NewGtin(), Name = "race" })));
            all.AddRange(results);

            // product delete against work order create
            var other = await ApiTestHelpers.CreateCustomerAsync(client, $"race-p-{i}");
            var product = await ApiTestHelpers.CreateProductAsync(client, other.Id);
            results = await Task.WhenAll(
                Task.Run(() => client.DeleteAsync($"/api/products/{product.Id}")),
                Task.Run(() => client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
                {
                    ProductId = product.Id, Quantity = 1, LotNumber = "RACE", ExpiryDate = new DateTime(2028, 6, 30)
                })));
            all.AddRange(results);
        }

        AssertNoServerError(all);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var liveProductUnderDeletedCustomer = await context.Products.IgnoreQueryFilters()
            .CountAsync(p => !p.IsDeleted && p.Customer.IsDeleted);
        var liveWorkOrderUnderDeletedProduct = await context.WorkOrders.IgnoreQueryFilters()
            .CountAsync(w => !w.IsDeleted && w.Product.IsDeleted);
        Assert.Equal(0, liveProductUnderDeletedCustomer);
        Assert.Equal(0, liveWorkOrderUnderDeletedProduct);
    }

    [Fact]
    public async Task ConcurrentAggregationsOfOneCompany_NeverShareAnSscc()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient();
        var customer = await ApiTestHelpers.CreateCustomerAsync(client);
        var product = await ApiTestHelpers.CreateProductAsync(client, customer.Id);
        var responses = new List<HttpResponseMessage>();

        for (var round = 0; round < 3; round++)
        {
            // four work orders of one company aggregate at the same moment: they compete for the same SSCC counter
            var workOrders = new List<Guid>();
            for (var k = 0; k < 4; k++)
            {
                var wo = await ApiTestHelpers.CreateWorkOrderAsync(client, product.Id, quantity: 4, serialStart: round * 1000 + k * 100 + 1);
                await ApiTestHelpers.VerifyAllAsync(client, wo.Id);
                workOrders.Add(wo.Id);
            }

            responses.AddRange(await Task.WhenAll(workOrders.Select(id =>
                Task.Run(() => client.PostAsync($"/api/workorders/{id}/aggregate", null)))));
        }

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ssccs = await context.PackingUnits.IgnoreQueryFilters().Select(u => u.SSCC).ToListAsync();
        Assert.Equal(12 * 3, ssccs.Count); // 4 serials, 2 per box, 2 boxes per pallet: 2 boxes and 1 pallet each
        Assert.Equal(ssccs.Count, ssccs.Distinct().Count());
        Assert.All(ssccs, sscc => Assert.Matches("^[0-9]{18}$", sscc));
    }

    [Fact]
    public async Task MixedReadAndWriteLoad_NeverAnswers5xx()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient();
        var customer = await ApiTestHelpers.CreateCustomerAsync(client);
        var product = await ApiTestHelpers.CreateProductAsync(client, customer.Id);

        var calls = Enumerable.Range(0, 60).Select(i => Task.Run(async () => (i % 3) switch
        {
            0 => await client.GetAsync("/api/workorders"),
            1 => await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
            {
                ProductId = product.Id, Quantity = 2, LotNumber = "LOAD", ExpiryDate = new DateTime(2028, 6, 30), SerialStart = i * 10 + 1
            }),
            _ => await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = $"load-{i}", GLN = ApiTestHelpers.NewGln() })
        }));

        var responses = await Task.WhenAll(calls);
        AssertNoServerError(responses);
        Assert.Equal(60, responses.Count(r => r.IsSuccessStatusCode));
    }

    [Fact]
    public async Task WriteLockHeldTooLong_PlainWriteAnswers503_ParentLockedWriteAnswers409_ReadsStayFast()
    {
        using var factory = new ConfiguredApiFactory(new() { ["Database:SqliteBusyTimeoutSeconds"] = "1" });
        var client = factory.CreateApiClient();
        var customer = await ApiTestHelpers.CreateCustomerAsync(client);

        // Another process holds the write lock (an open write transaction) for longer than the busy timeout
        using var blocker = new SqliteConnection($"Data Source={factory.DatabasePath}");
        blocker.Open();
        using (var begin = blocker.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE";
            begin.ExecuteNonQuery();
        }

        var read = await client.GetAsync("/api/customers"); // WAL: readers are not blocked by the writer
        var plain = await client.PostAsJsonAsync("/api/customers",
            new CreateCustomerDto { CompanyName = "blocked", GLN = ApiTestHelpers.NewGln() });
        var locked = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = customer.Id, GTIN = ApiTestHelpers.NewGtin(), Name = "blocked" });

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        await ApiTestHelpers.AssertProblemAsync(plain, HttpStatusCode.ServiceUnavailable);
        Assert.True(plain.Headers.RetryAfter is not null);
        await ApiTestHelpers.AssertProblemAsync(locked, HttpStatusCode.Conflict);

        using (var rollback = blocker.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK";
            rollback.ExecuteNonQuery();
        }

        var after = await client.PostAsJsonAsync("/api/products",
            new CreateProductDto { CustomerId = customer.Id, GTIN = ApiTestHelpers.NewGtin(), Name = "free" });
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
    }

    [Fact]
    public async Task WriteWaitingShorterThanTheBusyTimeout_Succeeds()
    {
        using var factory = new ConfiguredApiFactory(new() { ["Database:SqliteBusyTimeoutSeconds"] = "5" });
        var client = factory.CreateApiClient();
        await ApiTestHelpers.CreateCustomerAsync(client); // creates the database

        using var blocker = new SqliteConnection($"Data Source={factory.DatabasePath}");
        blocker.Open();
        using (var begin = blocker.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE";
            begin.ExecuteNonQuery();
        }

        var pending = Task.Run(() => client.PostAsJsonAsync("/api/customers",
            new CreateCustomerDto { CompanyName = "waits", GLN = ApiTestHelpers.NewGln() }));
        await Task.Delay(300);
        Assert.False(pending.IsCompleted, "the write should be waiting for the lock");

        using (var rollback = blocker.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK";
            rollback.ExecuteNonQuery();
        }

        Assert.Equal(HttpStatusCode.Created, (await pending).StatusCode);
    }

    [Fact]
    public void IsBusy_RecognisesBusyAndLocked_AlsoWrapped()
    {
        Assert.True(SqliteBusy.IsBusy(new SqliteException("database is locked", 5)));
        Assert.True(SqliteBusy.IsBusy(new SqliteException("table is locked", 6)));
        Assert.True(SqliteBusy.IsBusy(new DbUpdateException("x", new SqliteException("database is locked", 5))));
        Assert.False(SqliteBusy.IsBusy(new SqliteException("UNIQUE constraint failed", 19)));
        Assert.False(SqliteBusy.IsBusy(new InvalidOperationException()));
    }

    [Fact]
    public void ParentLockPolicy_RetriesLockConflictsOnly()
    {
        Assert.True(ParentLockPolicy.Default.IsRetryable(new SqliteException("database is locked", 5)));
        Assert.False(ParentLockPolicy.Default.IsRetryable(new SqliteException("UNIQUE constraint failed", 19)));
        Assert.False(ParentLockPolicy.Default.IsRetryable(new InvalidOperationException()));
    }
}
