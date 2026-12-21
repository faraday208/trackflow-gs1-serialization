namespace Trackflow.Application.Services;

/// <summary>
/// Conversions between the stored values (entities keep <see cref="DateTime"/>, written as UTC) and the types of the
/// JSON contract: instants are <see cref="DateTimeOffset"/> with an explicit +00:00 offset, the expiry is a <see cref="DateOnly"/>.
/// </summary>
public static class WireTime
{
    /// <summary>
    /// A stored UTC instant as a <see cref="DateTimeOffset"/> with offset zero. Providers return the value with
    /// <see cref="DateTimeKind.Unspecified"/> (SQL Server, SQLite): that means UTC here, so the kind is set without shifting the value.
    /// </summary>
    public static DateTimeOffset ToUtc(DateTime value) => new(value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public static DateTimeOffset? ToUtc(DateTime? value) => value is { } v ? ToUtc(v) : null;

    /// <summary>The calendar date of a stored expiry value: no time zone conversion, the date never moves.</summary>
    public static DateOnly ToDate(DateTime value) => DateOnly.FromDateTime(value);

    /// <summary>A calendar date as the stored value (midnight, no kind): the date never moves.</summary>
    public static DateTime ToStored(DateOnly value) => value.ToDateTime(TimeOnly.MinValue);
}
