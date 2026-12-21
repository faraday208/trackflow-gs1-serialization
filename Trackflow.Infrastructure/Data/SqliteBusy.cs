using Microsoft.Data.Sqlite;

namespace Trackflow.Infrastructure.Data;

/// <summary>
/// Recognises SQLite's "database is locked" failures. SQLite allows one writer at a time; a second writer waits up to the
/// busy timeout (see <see cref="SqlitePragmaInterceptor"/>) and then fails with SQLITE_BUSY (5) or, for a table lock inside one
/// connection, SQLITE_LOCKED (6). Such a failure is transient: the request can be repeated.
/// </summary>
public static class SqliteBusy
{
    private const int Busy = 5;
    private const int Locked = 6;

    /// <summary>True when <paramref name="exception"/> or one of its inner exceptions is SQLITE_BUSY or SQLITE_LOCKED.</summary>
    public static bool IsBusy(Exception exception)
    {
        for (var e = exception; e != null; e = e.InnerException)
        {
            if (e is SqliteException { SqliteErrorCode: Busy or Locked })
                return true;
        }

        return false;
    }
}
