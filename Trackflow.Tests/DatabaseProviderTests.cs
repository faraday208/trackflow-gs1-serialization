using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trackflow.API.Hosting;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

/// <summary>Provider selection and the SQLite settings of the demo deployment, on a real database file.</summary>
public class DatabaseProviderTests
{
    [Theory]
    [InlineData(null, DatabaseProvider.SqlServer)]
    [InlineData("", DatabaseProvider.SqlServer)]
    [InlineData("SqlServer", DatabaseProvider.SqlServer)]
    [InlineData("sqlite", DatabaseProvider.Sqlite)]
    [InlineData("  SQLITE ", DatabaseProvider.Sqlite)]
    public void ResolveProvider_ParsesTheConfiguredValue(string? value, DatabaseProvider expected)
    {
        Assert.Equal(expected, new DatabaseOptions { Provider = value }.ResolveProvider());
    }

    [Theory]
    [InlineData("Postgres")]
    [InlineData("0")]
    [InlineData("99")]
    public void ResolveProvider_UnknownValue_IsAnError(string value)
    {
        var e = Assert.Throws<InvalidOperationException>(() => new DatabaseOptions { Provider = value }.ResolveProvider());
        Assert.Contains("Database:Provider", e.Message);
        Assert.Contains("Sqlite", e.Message);
    }

    [Fact]
    public void Validate_RejectsNegativeBusyTimeout()
    {
        Assert.Throws<InvalidOperationException>(() => new DatabaseOptions { SqliteBusyTimeoutSeconds = 0 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new DatabaseOptions { SqliteBusyTimeoutSeconds = -1 }.Validate());
        new DatabaseOptions { SqliteBusyTimeoutSeconds = 1 }.Validate();
    }

    [Fact]
    public void PragmaInterceptor_RejectsATimeoutBelowOneSecond()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlitePragmaInterceptor(0));
        _ = new SqlitePragmaInterceptor(1);
    }

    [Fact]
    public void UnknownProvider_StopsTheApplicationAtStartup()
    {
        using var factory = new ConfiguredApiFactory(new() { ["Database:Provider"] = "Oracle" });

        var e = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Database:Provider 'Oracle'", e.ToString());
    }

    [Theory]
    [InlineData(null, "Microsoft.EntityFrameworkCore.SqlServer")]
    [InlineData("SqlServer", "Microsoft.EntityFrameworkCore.SqlServer")]
    [InlineData("Sqlite", "Microsoft.EntityFrameworkCore.Sqlite")]
    public void AddTrackflowDatabase_RegistersTheSelectedProvider(string? provider, string expectedProviderName)
    {
        var services = new ServiceCollection();
        services.AddTrackflowDatabase("Data Source=ignored.db;Server=ignored", new DatabaseOptions { Provider = provider });
        using var serviceProvider = services.BuildServiceProvider();

        using var scope = serviceProvider.CreateScope();
        Assert.Equal(expectedProviderName, scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ProviderName);
    }

    [Fact]
    public void AddTrackflowDatabase_WithoutConnectionString_IsAnError()
    {
        var e = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddTrackflowDatabase(" ", new DatabaseOptions()));
        Assert.Contains("ConnectionStrings:DefaultConnection", e.Message);
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=file::memory:?cache=shared")]
    [InlineData("Data Source=x.db;Mode=Memory")]
    public void SqliteFilePath_InMemory_IsNull(string connectionString)
    {
        Assert.Null(DatabaseSetup.SqliteFilePath(connectionString));
    }

    [Fact]
    public void EnsureSqliteDirectory_CreatesTheDirectoryOfTheFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "trackflow-dir-" + Guid.NewGuid().ToString("N"), "nested");
        try
        {
            DatabaseSetup.EnsureSqliteDirectory($"Data Source={Path.Combine(directory, "a.db")}");
            Assert.True(Directory.Exists(directory));
            DatabaseSetup.EnsureSqliteDirectory("Data Source=:memory:"); // nothing to create, no error
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(directory)!, recursive: true);
        }
    }

    [Fact]
    public async Task Sqlite_AppliesWalBusyTimeoutAndForeignKeys_ToEveryConnection()
    {
        using var factory = new ConfiguredApiFactory(new() { ["Database:SqliteBusyTimeoutSeconds"] = "2" });
        factory.CreateClient();

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await context.Database.OpenConnectionAsync();
        var connection = context.Database.GetDbConnection();

        Assert.Equal("wal", await Pragma(connection, "journal_mode"));
        Assert.Equal("2000", await Pragma(connection, "busy_timeout"));
        Assert.Equal(2, context.Database.GetCommandTimeout());
        Assert.Equal("1", await Pragma(connection, "foreign_keys"));
        Assert.Equal("1", await Pragma(connection, "synchronous")); // NORMAL
    }

    [Fact]
    public async Task Sqlite_EnforcesForeignKeys()
    {
        using var factory = new ConfiguredApiFactory();
        factory.CreateClient();

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO Products (Id, CustomerId, GTIN, Name, CreatedAt, IsDeleted) VALUES ({Guid.NewGuid()}, {Guid.NewGuid()}, '00000000000000', 'orphan', {DateTime.UtcNow}, 0)"));
    }

    [Fact]
    public async Task Sqlite_SoftDeleteFilteredUniqueIndexes_AllowReusingADeletedGlnButNotALiveOne()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient();
        var gln = ApiTestHelpers.NewGln();

        var first = await (await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "A", GLN = gln }))
            .ExpectAsync<CustomerDto>(HttpStatusCode.Created);
        var duplicate = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "B", GLN = gln });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/customers/{first.Id}")).StatusCode);
        var again = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "C", GLN = gln });
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await context.Database.OpenConnectionAsync();
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE name = 'IX_Customers_GLN'";
        var sql = (string?)await command.ExecuteScalarAsync();
        Assert.Contains("UNIQUE", sql);
        Assert.Contains("[IsDeleted] = 0", sql); // the filtered (partial) index survived the translation to SQLite
    }

    private static async Task<string> Pragma(System.Data.Common.DbConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {name}";
        return Convert.ToString(await command.ExecuteScalarAsync())!;
    }
}
