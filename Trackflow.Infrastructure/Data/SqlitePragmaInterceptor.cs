using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Trackflow.Infrastructure.Data;

/// <summary>
/// Applies the connection settings a small multi-request web app needs to every SQLite connection EF opens.
/// <list type="bullet">
/// <item><c>journal_mode = WAL</c>: readers never block the writer and the writer never blocks readers, so the many GET
/// requests of a demo do not queue behind a write. The mode is stored in the database file; repeating the pragma on a
/// database that is already in WAL is a no-op. (WAL needs a local file system: not a network share.)</item>
/// <item><c>busy_timeout</c>: a second writer waits for the first instead of failing at once with "database is locked".
/// Transactions here are short (one request), so a few seconds is plenty; if it expires the request fails with
/// SQLITE_BUSY, which the parent lock retries and the API answers with 409 / 503, never with a 500.
/// Microsoft.Data.Sqlite additionally retries a busy statement until the EF command timeout, so the effective wait is
/// the larger of the two; the application sets both to the same value (<c>Database:SqliteBusyTimeoutSeconds</c>).</item>
/// <item><c>foreign_keys = ON</c>: SQLite enforces foreign keys only when asked, per connection.</item>
/// <item><c>synchronous = NORMAL</c>: in WAL mode this cannot corrupt the database; after a power loss the last committed
/// transactions may be missing. A fair trade for a demo database that is recreated daily, and far fewer fsyncs on a Pi.</item>
/// </list>
/// The busy timeout is set first so that switching to WAL on a busy database already waits.
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    public const int DefaultBusyTimeoutSeconds = 5;

    private readonly string _pragmas;

    public SqlitePragmaInterceptor(int busyTimeoutSeconds = DefaultBusyTimeoutSeconds)
    {
        if (busyTimeoutSeconds < 1)
            throw new ArgumentOutOfRangeException(nameof(busyTimeoutSeconds), "The busy timeout must be at least one second");

        _pragmas = $"PRAGMA busy_timeout = {busyTimeoutSeconds * 1000}; PRAGMA foreign_keys = ON; " +
                   "PRAGMA synchronous = NORMAL; PRAGMA journal_mode = WAL;";
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        Apply(connection);

    public override Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Apply(connection);
        return Task.CompletedTask;
    }

    private void Apply(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = _pragmas;
        command.ExecuteNonQuery();
    }
}
