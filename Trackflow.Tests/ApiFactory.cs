using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Trackflow.Infrastructure.Data;

namespace Trackflow.Tests;

/// <summary>
/// Hosts the real API (middleware, authentication, controllers) on a SQLite in-memory database, so no SQL Server is needed.
/// Program creates the schema from the model for non-SQL Server providers instead of running the SQL Server migrations.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string? _apiKey;
    private readonly string _environment;
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public ApiFactory(string? apiKey, string environment = "Development")
    {
        _apiKey = apiKey;
        _environment = environment;
        _connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        // Outside Development the host does not read the manifest of the referenced Trackflow.Web project on its own; the panel is served from it
        builder.UseStaticWebAssets();
        // Program insists on a connection string; the value is never used because the context is replaced below
        builder.UseSetting("ConnectionStrings:DefaultConnection", "Server=unused;Database=unused");
        if (_apiKey is not null)
            builder.UseSetting("Auth:ApiKey", _apiKey);

        builder.ConfigureServices(services =>
        {
            // EF Core 9+ keeps the configuration of every AddDbContext call; both registrations must go, or the
            // SQL Server provider of Program would be registered next to SQLite
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _connection.Dispose();
    }
}
