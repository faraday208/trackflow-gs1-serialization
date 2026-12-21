using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Trackflow.Infrastructure.Data;

/// <summary>
/// Tells "this write lost against a concurrent write of the same value" apart from every other database failure.
///
/// Application-level checks such as "GLN not used yet" are only a courtesy for the sequential case: two requests can
/// both pass the check and the unique index then rejects the second insert. The database keeps the data correct;
/// this helper lets a service answer that request with the same validation error as the sequential duplicate.
/// It identifies the violated index precisely, so a violation of any other constraint is never mistaken for it.
///
/// Provider-aware: SQL Server reports error 2601 (unique index) or 2627 (unique / primary key constraint) and names the
/// index or constraint in the message. SQLite reports constraint error 19 with "UNIQUE constraint failed: Table.Column" (it does not
/// name the index, so the column is matched). Neither exception is retryable, so <see cref="ParentLockPolicy"/> never
/// retries it and the parent-lock transaction rolls back when it propagates.
/// </summary>
public static class UniqueViolationExtensions
{
    private const int SqlServerUniqueIndex = 2601;
    private const int SqlServerUniqueConstraint = 2627;

    /// <summary>
    /// True when <paramref name="exception"/> (or an inner exception) is a violation of the unique index, or the primary
    /// key, that consists of the single property <paramref name="propertyName"/> of <typeparamref name="TEntity"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The model has no such single-property unique index or key (a coding error).</exception>
    public static bool IsUniqueViolation<TEntity>(this AppDbContext context, Exception exception, string propertyName)
        where TEntity : class
    {
        var entityType = context.Model.FindEntityType(typeof(TEntity))
            ?? throw new InvalidOperationException($"{typeof(TEntity).Name} is not part of the model");
        var property = entityType.FindProperty(propertyName)
            ?? throw new InvalidOperationException($"{typeof(TEntity).Name}.{propertyName} is not part of the model");
        var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());

        var constraintNames = entityType.GetIndexes()
            .Where(i => i.IsUnique && i.Properties.Count == 1 && i.Properties[0] == property)
            .Select(i => i.GetDatabaseName(table)!)
            .ToList();
        var key = entityType.FindPrimaryKey();
        if (key != null && key.Properties.Count == 1 && key.Properties[0] == property)
            constraintNames.Add(key.GetName(table)!);
        if (constraintNames.Count == 0)
            throw new InvalidOperationException($"{typeof(TEntity).Name}.{propertyName} has no single-column unique index or key");

        var sqliteColumn = new Regex(
            $@"(?:UNIQUE constraint failed: |, ){Regex.Escape(table.Name + "." + property.GetColumnName(table))}(?:,|'|\.|$)");

        for (var e = exception; e != null; e = e.InnerException)
        {
            switch (e)
            {
                case SqlException { Number: SqlServerUniqueIndex or SqlServerUniqueConstraint } sql
                    when constraintNames.Any(n => sql.Message.Contains($"'{n}'", StringComparison.Ordinal)):
                    return true;
                // SqliteException derives from DbException (this project does not reference the SQLite package); its
                // ErrorCode is an HRESULT, so the message ("SQLite Error 19: 'UNIQUE constraint failed: Table.Column'") is what identifies it
                case DbException sqlite when sqliteColumn.IsMatch(sqlite.Message):
                    return true;
            }
        }

        return false;
    }
}
