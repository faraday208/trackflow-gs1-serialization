using Trackflow.Infrastructure.Data;

namespace Trackflow.API.Hosting;

public enum DatabaseProvider
{
    SqlServer,
    Sqlite
}

/// <summary>Configuration section <c>Database</c>: which database engine the API uses.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary><c>SqlServer</c> (default) or <c>Sqlite</c>; case-insensitive.</summary>
    public string? Provider { get; set; }

    /// <summary>
    /// SQLite only: how long a writer waits for the write lock before failing with "database is locked". It is applied as
    /// the EF command timeout (Microsoft.Data.Sqlite keeps retrying a busy statement until the command timeout) and as the
    /// SQLite busy timeout. It therefore also caps the run time of any single statement.
    /// </summary>
    public int SqliteBusyTimeoutSeconds { get; set; } = SqlitePragmaInterceptor.DefaultBusyTimeoutSeconds;

    public DatabaseProvider ResolveProvider()
    {
        if (string.IsNullOrWhiteSpace(Provider))
            return DatabaseProvider.SqlServer;

        // Names only: Enum.TryParse would also accept numbers such as "0" or "99"
        foreach (var name in Enum.GetNames<DatabaseProvider>())
        {
            if (string.Equals(name, Provider.Trim(), StringComparison.OrdinalIgnoreCase))
                return Enum.Parse<DatabaseProvider>(name);
        }

        throw new InvalidOperationException(
            $"Database:Provider '{Provider}' is not supported. Use '{nameof(DatabaseProvider.SqlServer)}' (default) " +
            $"or '{nameof(DatabaseProvider.Sqlite)}'.");
    }

    public void Validate()
    {
        ResolveProvider();
        if (SqliteBusyTimeoutSeconds < 1)
            throw new InvalidOperationException("Database:SqliteBusyTimeoutSeconds must be at least 1.");
    }
}

/// <summary>Configuration section <c>Demo</c>: public demo mode (off by default).</summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    public bool Enabled { get; set; }

    /// <summary>UTC hour (0-23) at which the daily reset starts.</summary>
    public int ResetHourUtc { get; set; } = 3;

    /// <summary>
    /// The reset deletes and recreates the database. On SQL Server that is only done when this flag is set, so that a
    /// forgotten <c>Demo:Enabled</c> can never wipe a real database.
    /// </summary>
    public bool AllowResetOnSqlServer { get; set; }

    /// <summary>How long a reset waits for running requests to finish before it gives up and tries again later.</summary>
    public int ResetDrainTimeoutSeconds { get; set; } = 30;

    /// <summary>Delay before a failed reset is tried again.</summary>
    public int ResetRetryMinutes { get; set; } = 15;

    /// <summary>The public demo operator account (<c>Demo:Operator</c>). Sign-in is offered only when demo mode is on and both values are set.</summary>
    public DemoOperatorOptions Operator { get; set; } = new();

    public void Validate()
    {
        if (ResetHourUtc is < 0 or > 23)
            throw new InvalidOperationException("Demo:ResetHourUtc must be between 0 and 23.");
        if (ResetDrainTimeoutSeconds < 1)
            throw new InvalidOperationException("Demo:ResetDrainTimeoutSeconds must be at least 1.");
        if (ResetRetryMinutes < 1)
            throw new InvalidOperationException("Demo:ResetRetryMinutes must be at least 1.");
    }
}

/// <summary>
/// Configuration section <c>Demo:Operator</c>. The credential is published on purpose (the panel's sign-in page shows it to every
/// visitor), so it protects nothing: it only separates "may run the line workflow" from "may delete and reset". It comes from
/// configuration or the environment (<c>Demo__Operator__Email</c>, <c>Demo__Operator__Password</c>), never from the source.
/// </summary>
public sealed class DemoOperatorOptions
{
    public string? Email { get; set; }

    public string? Password { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Password);

    /// <summary>Exactly one of the two values is set: almost certainly a mistake worth a log line.</summary>
    public bool IsPartlyConfigured => !IsConfigured && (!string.IsNullOrWhiteSpace(Email) || !string.IsNullOrWhiteSpace(Password));
}

/// <summary>Configuration section <c>RateLimit</c>: per-client-IP request limits (off by default).</summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimit";

    public bool Enabled { get; set; }

    /// <summary>Requests of any method per client IP and window.</summary>
    public int PermitLimit { get; set; } = 300;

    /// <summary>Write requests (everything except GET, HEAD, OPTIONS) per client IP and window; stricter than the general limit.</summary>
    public int WriteLimit { get; set; } = 30;

    /// <summary>Sign-in attempts (<c>POST /api/auth/login</c>) per client IP and window; stricter than the write limit.</summary>
    public int LoginLimit { get; set; } = 10;

    public int WindowSeconds { get; set; } = 60;

    public void Validate()
    {
        if (!Enabled)
            return;
        if (PermitLimit < 1 || WriteLimit < 1 || LoginLimit < 1)
            throw new InvalidOperationException("RateLimit:PermitLimit, RateLimit:WriteLimit and RateLimit:LoginLimit must be at least 1.");
        if (WindowSeconds < 1)
            throw new InvalidOperationException("RateLimit:WindowSeconds must be at least 1.");
    }
}

/// <summary>Configuration section <c>Proxy</c>: how the client address is found behind a reverse proxy or tunnel.</summary>
public sealed class ProxyOptions
{
    public const string SectionName = "Proxy";

    /// <summary>
    /// Honour the forwarded headers, but only on requests that arrive from a loopback or private address (the proxy).
    /// Leave off when the API is reachable directly: a client could otherwise choose its own address.
    /// </summary>
    public bool TrustForwardedHeaders { get; set; }

    /// <summary>Header that carries the client address: <c>X-Forwarded-For</c> (default) or, behind Cloudflare, <c>CF-Connecting-IP</c>.</summary>
    public string ForwardedForHeader { get; set; } = "X-Forwarded-For";

    public void Validate()
    {
        if (TrustForwardedHeaders && string.IsNullOrWhiteSpace(ForwardedForHeader))
            throw new InvalidOperationException("Proxy:ForwardedForHeader must not be empty.");
    }
}

/// <summary>Configuration section <c>Limits</c>: resource caps against disk and memory exhaustion. Unset means no extra limit.</summary>
public sealed class LimitsOptions
{
    public const string SectionName = "Limits";

    /// <summary>Largest work order quantity (the built-in maximum of 10,000 always applies).</summary>
    public int? MaxWorkOrderQuantity { get; set; }

    /// <summary>Largest number of live (not deleted) work orders.</summary>
    public int? MaxLiveWorkOrders { get; set; }

    /// <summary>Largest number of serial numbers in the database, soft-deleted ones included.</summary>
    public int? MaxStoredSerialNumbers { get; set; }

    /// <summary>Largest request body in bytes (Kestrel answers 413 above it; its own default is about 30 MB).</summary>
    public long? MaxRequestBodyBytes { get; set; }

    public void Validate()
    {
        if (MaxWorkOrderQuantity is < 1 || MaxLiveWorkOrders is < 1 || MaxStoredSerialNumbers is < 1 || MaxRequestBodyBytes is < 1)
            throw new InvalidOperationException("The Limits:* values must be at least 1 when set.");
    }

    public Application.Services.WorkOrderLimits ToWorkOrderLimits() =>
        new(MaxWorkOrderQuantity, MaxLiveWorkOrders, MaxStoredSerialNumbers);
}
