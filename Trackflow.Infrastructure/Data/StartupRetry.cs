using Microsoft.Data.SqlClient;

namespace Trackflow.Infrastructure.Data;

/// <summary>
/// Bounded retry for work that runs once at startup (the migration). After a SQL Server restart the container
/// reports healthy while the application database is still in recovery; EF then cannot open it, assumes it does not
/// exist, tries to create it and fails with a SqlException. A few seconds later the same call succeeds, so the
/// startup waits instead of dying. The last failure is rethrown so the process still exits with the real error.
/// </summary>
public sealed class StartupRetry
{
    /// <summary>Waits before retry 1, 2, ...; the number of attempts is the number of delays plus one.</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultDelays = new[]
    {
        TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(30)
    }; // 60 seconds in total, 6 attempts

    private readonly IReadOnlyList<TimeSpan> _delays;
    private readonly Func<TimeSpan, Task> _wait;
    private readonly Func<Exception, bool> _isRetryable;

    public StartupRetry(IReadOnlyList<TimeSpan>? delays = null, Func<TimeSpan, Task>? wait = null,
        Func<Exception, bool>? isRetryable = null)
    {
        _delays = delays ?? DefaultDelays;
        _wait = wait ?? (delay => Task.Delay(delay));
        _isRetryable = isRetryable ?? IsSqlException;
    }

    /// <summary>
    /// Any SqlException, also wrapped by EF: during startup after a restart the errors vary (1801 "already exists",
    /// 4060 cannot open database, 921 database has not been recovered, login and connection failures), so no list
    /// of numbers is kept. A permanent error costs one minute of retries and is then rethrown unchanged.
    /// </summary>
    public static bool IsSqlException(Exception exception) => FindSqlException(exception) != null;

    /// <summary>The first SqlException in the exception chain, for logging its error number.</summary>
    public static SqlException? FindSqlException(Exception exception)
    {
        for (var e = exception; e != null; e = e.InnerException)
        {
            if (e is SqlException sql)
                return sql;
        }

        return null;
    }

    /// <param name="action">The work to run.</param>
    /// <param name="onRetry">Called before each wait with the attempt that failed (1-based), the exception and the delay.</param>
    public void Run(Action action, Action<int, Exception, TimeSpan>? onRetry = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (attempt <= _delays.Count && _isRetryable(e))
            {
                var delay = _delays[attempt - 1];
                onRetry?.Invoke(attempt, e, delay);
                _wait(delay).GetAwaiter().GetResult();
            }
        }
    }
}
