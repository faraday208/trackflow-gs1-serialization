using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Trackflow.API.Hosting;
using Trackflow.Infrastructure.Data;

namespace Trackflow.API.Demo;

public interface IDemoReset
{
    /// <exception cref="DemoResetRefusedException">The configuration forbids resetting this database.</exception>
    Task ResetAsync(CancellationToken cancellationToken);
}

/// <summary>The reset refused to run because it would wipe a database that was not explicitly released for it.</summary>
public sealed class DemoResetRefusedException : InvalidOperationException
{
    public DemoResetRefusedException(string message) : base(message)
    {
    }
}

/// <summary>
/// Recreates the demo database and seeds it again.
///
/// SQLite: the new database is built and seeded in a separate file first, while the old one keeps serving requests
/// (the seed takes seconds because the printer and camera simulations have delays). Then the gate is closed (new
/// requests get 503), the running requests are awaited, the old files are replaced by one atomic rename and the gate is
/// opened. A failure while building leaves the old database untouched, so there is never a half-built database.
///
/// SQL Server: only with <see cref="DemoOptions.AllowResetOnSqlServer"/>; otherwise the reset refuses to run, so a
/// forgotten <c>Demo:Enabled</c> cannot wipe a real database. The database is dropped and recreated in place while the
/// gate is closed; that path is not atomic (a failure in the middle leaves an incomplete database, and the next attempt
/// starts again).
/// </summary>
public sealed class DemoDatabaseReset : IDemoReset
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _configuration;
    private readonly DatabaseOptions _database;
    private readonly DemoOptions _demo;
    private readonly DemoResetGate _gate;
    private readonly DemoSeeder _seeder;
    private readonly ILogger<DemoDatabaseReset> _logger;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public DemoDatabaseReset(
        IServiceScopeFactory scopes, IConfiguration configuration, DatabaseOptions database, DemoOptions demo,
        DemoResetGate gate, DemoSeeder seeder, ILogger<DemoDatabaseReset> logger)
    {
        _scopes = scopes;
        _configuration = configuration;
        _database = database;
        _demo = demo;
        _gate = gate;
        _seeder = seeder;
        _logger = logger;
    }

    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        var provider = _database.ResolveProvider();
        if (provider == DatabaseProvider.SqlServer && !_demo.AllowResetOnSqlServer)
            throw new DemoResetRefusedException(
                "The demo reset refuses to run on SQL Server: it would drop and recreate the database. " +
                "Set Demo:AllowResetOnSqlServer=true only for a database that holds nothing but demo data.");

        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            _logger.LogInformation("Demo reset started ({Provider})", provider);
            if (provider == DatabaseProvider.Sqlite)
                await ResetSqliteAsync(cancellationToken);
            else
                await ResetSqlServerAsync(cancellationToken);
            _logger.LogInformation("Demo reset finished");
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task ResetSqliteAsync(CancellationToken cancellationToken)
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection")!;
        var path = DatabaseSetup.SqliteFilePath(connectionString)
            ?? throw new InvalidOperationException("The demo reset needs a SQLite file database, not an in-memory one.");
        var staging = path + ".reset";

        DeleteDatabaseFiles(staging);
        try
        {
            // Pooling off: closing the context closes the file, which checkpoints and removes its write-ahead log
            var stagingConnection = new SqliteConnectionStringBuilder { DataSource = staging, Pooling = false }.ToString();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(stagingConnection, sqlite => sqlite.CommandTimeout(_database.SqliteBusyTimeoutSeconds))
                .AddInterceptors(new SqlitePragmaInterceptor(_database.SqliteBusyTimeoutSeconds))
                .Options;
            await using (var context = new AppDbContext(options))
            {
                await context.Database.EnsureCreatedAsync(cancellationToken);
                await _seeder.SeedIfEmptyAsync(context, cancellationToken);
                await context.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
            }

            if (File.Exists(staging + "-wal") && new FileInfo(staging + "-wal").Length > 0)
                throw new InvalidOperationException("The new demo database still has an open write-ahead log; refusing to swap it in.");

            var drained = await _gate.CloseAsync(TimeSpan.FromSeconds(_demo.ResetDrainTimeoutSeconds), cancellationToken);
            if (!drained)
                throw new TimeoutException(
                    $"Running requests did not finish within {_demo.ResetDrainTimeoutSeconds} s; the reset was postponed.");
            try
            {
                SqliteConnection.ClearAllPools(); // closes every pooled connection to the old file
                File.Delete(path + "-wal");
                File.Delete(path + "-shm");
                File.Move(staging, path, overwrite: true);
            }
            finally
            {
                _gate.Open();
            }
        }
        finally
        {
            DeleteDatabaseFiles(staging);
        }
    }

    private async Task ResetSqlServerAsync(CancellationToken cancellationToken)
    {
        var drained = await _gate.CloseAsync(TimeSpan.FromSeconds(_demo.ResetDrainTimeoutSeconds), cancellationToken);
        if (!drained)
            throw new TimeoutException(
                $"Running requests did not finish within {_demo.ResetDrainTimeoutSeconds} s; the reset was postponed.");
        try
        {
            using var scope = _scopes.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await context.Database.EnsureDeletedAsync(cancellationToken);
            await context.Database.MigrateAsync(cancellationToken);
            await _seeder.SeedIfEmptyAsync(context, cancellationToken);
        }
        finally
        {
            _gate.Open();
        }
    }

    private static void DeleteDatabaseFiles(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            File.Delete(file);
    }
}
