using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Trackflow.Infrastructure.Data;

namespace Trackflow.API.Hosting;

public static class DatabaseSetup
{
    private const string MissingConnectionString =
        "ConnectionStrings:DefaultConnection is not configured. " +
        "Supply it via the ConnectionStrings__DefaultConnection environment variable or user-secrets.";

    /// <summary>
    /// Registers <see cref="AppDbContext"/> for the configured provider. SQL Server is the default and is configured
    /// exactly as before. SQLite gets the pragmas of <see cref="SqlitePragmaInterceptor"/>.
    /// </summary>
    public static void AddTrackflowDatabase(this IServiceCollection services, string? connectionString, DatabaseOptions options)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(MissingConnectionString);

        if (options.ResolveProvider() == DatabaseProvider.Sqlite)
        {
            var interceptor = new SqlitePragmaInterceptor(options.SqliteBusyTimeoutSeconds);
            services.AddDbContext<AppDbContext>(o => o
                .UseSqlite(connectionString, sqlite => sqlite.CommandTimeout(options.SqliteBusyTimeoutSeconds))
                .AddInterceptors(interceptor));
        }
        else
        {
            services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString));
        }
    }

    /// <summary>The absolute path of a SQLite file database, or null for an in-memory database.</summary>
    public static string? SqliteFilePath(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (builder.Mode == SqliteOpenMode.Memory
            || string.IsNullOrWhiteSpace(builder.DataSource)
            || builder.DataSource == ":memory:"
            || builder.DataSource.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase))
            return null;

        return Path.GetFullPath(builder.DataSource);
    }

    /// <summary>Creates the directory of a SQLite file database (the volume mount point may be empty on first start).</summary>
    public static void EnsureSqliteDirectory(string connectionString)
    {
        var path = SqliteFilePath(connectionString);
        if (path is not null)
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }
}
