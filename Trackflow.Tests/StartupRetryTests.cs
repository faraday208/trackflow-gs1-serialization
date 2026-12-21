using Trackflow.Infrastructure.Data;

namespace Trackflow.Tests;

/// <summary>
/// The startup retry is tested with an injected predicate and wait: a real SqlException cannot be constructed
/// outside the driver, and the tests must not sleep.
/// </summary>
public class StartupRetryTests
{
    private static readonly TimeSpan[] Delays = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) };

    private sealed class Transient : Exception
    {
        public Transient(string message) : base(message) { }
    }

    private static StartupRetry NewRetry(List<TimeSpan> waits) =>
        new(Delays, delay => { waits.Add(delay); return Task.CompletedTask; }, e => e is Transient);

    [Fact]
    public void SucceedsFirstTime_DoesNotWait()
    {
        var waits = new List<TimeSpan>();
        var calls = 0;

        NewRetry(waits).Run(() => calls++);

        Assert.Equal(1, calls);
        Assert.Empty(waits);
    }

    [Fact]
    public void SucceedsAfterFailures_WaitsWithIncreasingDelays()
    {
        var waits = new List<TimeSpan>();
        var reported = new List<int>();
        var calls = 0;

        NewRetry(waits).Run(() =>
        {
            if (++calls <= 2)
                throw new Transient("recovering");
        }, (attempt, _, _) => reported.Add(attempt));

        Assert.Equal(3, calls);
        Assert.Equal(new[] { Delays[0], Delays[1] }, waits);
        Assert.Equal(new[] { 1, 2 }, reported);
    }

    [Fact]
    public void GivesUpAfterConfiguredAttempts_AndRethrowsTheLastException()
    {
        var waits = new List<TimeSpan>();
        var calls = 0;

        var e = Assert.Throws<Transient>(() => NewRetry(waits).Run(() => throw new Transient($"failure {++calls}")));

        Assert.Equal(Delays.Length + 1, calls);
        Assert.Equal($"failure {Delays.Length + 1}", e.Message);
        Assert.Equal(Delays, waits);
    }

    [Fact]
    public void NonRetryableException_IsNotRetried()
    {
        var waits = new List<TimeSpan>();
        var calls = 0;

        Assert.Throws<InvalidOperationException>(() => NewRetry(waits).Run(() =>
        {
            calls++;
            throw new InvalidOperationException("permanent");
        }));

        Assert.Equal(1, calls);
        Assert.Empty(waits);
    }

    [Fact]
    public void DefaultPolicy_CoversAboutOneMinute_AndIgnoresNonSqlExceptions()
    {
        Assert.InRange(StartupRetry.DefaultDelays.Sum(d => d.TotalSeconds), 45, 75);
        Assert.False(StartupRetry.IsSqlException(new InvalidOperationException("x", new TimeoutException())));
    }
}
