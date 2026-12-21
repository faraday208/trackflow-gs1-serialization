using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Trackflow.Domain.Entities;

namespace Trackflow.Infrastructure.Data;

/// <summary>
/// Raised when an operation lost a race and could not be completed even after the bounded internal retry.
/// The API maps it to HTTP 409; the caller can simply repeat the request.
/// </summary>
public class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Retry settings of <see cref="ParentLockExtensions.WithParentLockAsync{TParent, TResult}"/>.</summary>
/// <param name="MaxAttempts">Total number of attempts (first try included).</param>
/// <param name="IsRetryable">True for failures that mean "the database chose this transaction as a victim, run it again".</param>
/// <param name="Backoff">Delay before the given retry (1-based), jittered so that two victims do not collide again.</param>
public sealed record ParentLockPolicy(int MaxAttempts, Func<Exception, bool> IsRetryable, Func<int, TimeSpan> Backoff)
{
    private const int SqlServerDeadlockVictim = 1205;

    public static ParentLockPolicy Default { get; } = new(
        MaxAttempts: 4,
        IsRetryable: IsLockConflict,
        Backoff: attempt => TimeSpan.FromMilliseconds(Random.Shared.Next(10, 40) * attempt));

    /// <summary>
    /// A failure worth running the transaction again: a SQL Server deadlock victim or a SQLite lock that outlasted the
    /// busy timeout (see <see cref="SqliteBusy"/>).
    /// </summary>
    public static bool IsLockConflict(Exception exception) => IsDeadlock(exception) || SqliteBusy.IsBusy(exception);

    /// <summary>SQL Server error 1205, possibly wrapped in a DbUpdateException or an execution strategy exception.</summary>
    public static bool IsDeadlock(Exception exception)
    {
        for (var e = exception; e != null; e = e.InnerException)
        {
            if (e is SqlException { Number: SqlServerDeadlockVictim })
                return true;
        }

        return false;
    }
}

/// <summary>
/// Referential integrity under soft delete.
///
/// With hard deletes the foreign keys made it impossible for a child to reference a missing parent. A soft-deleted
/// parent row still exists, so the foreign key no longer protects, and "check the parent / children, then act"
/// in application code is a race: a delete that has already checked for children and a create that has already checked
/// for the parent can both succeed and leave a live child under a deleted parent.
///
/// The fix is parent-row locking, used by both sides of every parent/child pair. Inside a transaction the caller first
/// writes to the parent row (this takes an exclusive row lock that the database holds until commit or rollback), and
/// only then checks and changes the children:
///   - a creator (or anyone who adds or moves children) locks the parent, so a concurrent delete of that parent waits;
///   - a deleter locks the parent, so concurrent creators wait, and then sees every committed child when it checks.
/// The lock write goes through the soft-delete query filter, so a parent that is already deleted is reported as missing.
/// All participants take exactly one parent lock before touching anything else, so they cannot deadlock each other;
/// the bounded retry only covers a deadlock with an unrelated statement.
///
/// Provider-agnostic: it is an ordinary UPDATE, so it works the same on SQL Server (row locks across connections)
/// and on SQLite (single writer). The lock write sets <see cref="BaseEntity.UpdatedAt"/> to the current time, which
/// is the only visible side effect: the parent is stamped as modified when a child is added or moved.
/// </summary>
public static class ParentLockExtensions
{
    /// <summary>
    /// Runs <paramref name="work"/> in a transaction while holding the lock of the live <typeparamref name="TParent"/>
    /// row <paramref name="parentId"/>. If that row does not exist (or is soft-deleted), <paramref name="work"/> is not
    /// run and <paramref name="onParentMissing"/> supplies the result (or throws the caller's validation error).
    /// <para>
    /// <paramref name="work"/> must load everything it needs itself (it runs again after a deadlock) and must not
    /// depend on entities tracked before the call. If the context already has a transaction, the lock joins it:
    /// no retry is possible then, and a deadlock surfaces as <see cref="ConcurrencyConflictException"/>.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> is observed by every database call and by the retry backoff. A cancelled
    /// operation is never retried: the transaction is rolled back by its disposal, so nothing of the unit of work
    /// stays behind. (Once the commit itself is in flight the database decides, atomically, whether it took effect.)
    /// </para>
    /// </summary>
    /// <exception cref="ConcurrencyConflictException">The transaction was a deadlock victim on every attempt.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<TResult> WithParentLockAsync<TParent, TResult>(
        this AppDbContext context,
        Guid parentId,
        Func<Task<TResult>> work,
        Func<TResult> onParentMissing,
        ParentLockPolicy? policy = null,
        CancellationToken cancellationToken = default)
        where TParent : BaseEntity
    {
        policy ??= ParentLockPolicy.Default;

        if (context.Database.CurrentTransaction != null)
        {
            try
            {
                return await RunLockedAsync<TParent, TResult>(context, parentId, work, onParentMissing, cancellationToken);
            }
            catch (Exception ex) when (policy.IsRetryable(ex))
            {
                throw new ConcurrencyConflictException(ConflictMessage, ex);
            }
        }

        // User transactions must run inside the execution strategy so that enabling retry-on-failure later does not break them.
        var strategy = context.Database.CreateExecutionStrategy();
        var invocations = 0;
        return await strategy.ExecuteAsync(async ct =>
        {
            for (var attempt = 1; ; attempt++)
            {
                // A repeated run (ours or the strategy's) must not see entities tracked by the failed one
                if (invocations++ > 0)
                    context.ChangeTracker.Clear();

                Exception? victim;
                try
                {
                    // Beginning the transaction is inside the try: SQLite takes its write lock at BEGIN, so a busy
                    // database fails here, and that has to be retried like a deadlock
                    await using var transaction = await context.Database.BeginTransactionAsync(ct);

                    // EF Core wraps every SaveChanges of a user transaction in a savepoint and rolls back to it when the
                    // save fails. Here any failure rolls back the whole transaction anyway, so the savepoint is never
                    // needed, and on a cancelled request its rollback fails too and EF logs two errors for the cancellation.
                    var savepoints = context.Database.AutoSavepointsEnabled;
                    context.Database.AutoSavepointsEnabled = false;
                    TResult result;
                    try
                    {
                        result = await RunLockedAsync<TParent, TResult>(context, parentId, work, onParentMissing, ct);
                    }
                    finally
                    {
                        context.Database.AutoSavepointsEnabled = savepoints;
                    }

                    await transaction.CommitAsync(ct);
                    return result;
                }
                catch (Exception ex) when (policy.IsRetryable(ex))
                {
                    victim = ex; // the transaction (if it was begun) is rolled back by its disposal before the backoff
                }

                if (attempt >= policy.MaxAttempts)
                    throw new ConcurrencyConflictException(ConflictMessage, victim);

                await Task.Delay(policy.Backoff(attempt), ct);
            }
        }, cancellationToken);
    }

    private const string ConflictMessage =
        "The request conflicted with a concurrent change and could not be completed. Please retry.";

    private static async Task<TResult> RunLockedAsync<TParent, TResult>(
        AppDbContext context, Guid parentId, Func<Task<TResult>> work, Func<TResult> onParentMissing,
        CancellationToken cancellationToken)
        where TParent : BaseEntity
    {
        // The write (not a read) is what takes the exclusive row lock; the soft-delete filter excludes deleted parents.
        var locked = await context.Set<TParent>()
            .Where(e => e.Id == parentId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.UpdatedAt, DateTime.UtcNow), cancellationToken);

        return locked == 0 ? onParentMissing() : await work();
    }
}
