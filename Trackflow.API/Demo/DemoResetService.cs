using Trackflow.API.Hosting;

namespace Trackflow.API.Demo;

/// <summary>When the next daily reset is due.</summary>
public static class DemoSchedule
{
    /// <summary>The first moment strictly after <paramref name="now"/> at which the UTC clock shows <paramref name="hourUtc"/>:00.</summary>
    public static DateTimeOffset NextResetAfter(DateTimeOffset now, int hourUtc)
    {
        var utc = now.ToUniversalTime();
        var today = new DateTimeOffset(utc.Date.AddHours(hourUtc), TimeSpan.Zero);
        return today > utc ? today : today.AddDays(1);
    }
}

/// <summary>
/// Waits for the configured UTC hour every day and runs the reset. The clock is a <see cref="TimeProvider"/>, so tests
/// drive it with a fake. A failed reset is logged and tried again after <see cref="DemoOptions.ResetRetryMinutes"/>;
/// a refused one (configuration forbids it) is logged once and ends the schedule.
/// </summary>
public sealed class DemoResetService : BackgroundService
{
    private readonly IDemoReset _reset;
    private readonly DemoOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<DemoResetService> _logger;

    public DemoResetService(IDemoReset reset, DemoOptions options, TimeProvider time, ILogger<DemoResetService> logger)
    {
        _reset = reset;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = _time.GetUtcNow();
                var next = DemoSchedule.NextResetAfter(now, _options.ResetHourUtc);
                _logger.LogInformation("Next demo reset at {Next:u}", next);
                await Task.Delay(next - now, _time, stoppingToken);

                while (!await TryResetAsync(stoppingToken))
                    await Task.Delay(TimeSpan.FromMinutes(_options.ResetRetryMinutes), _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
        catch (DemoResetRefusedException e)
        {
            _logger.LogError("{Message} The daily reset is disabled.", e.Message);
        }
    }

    private async Task<bool> TryResetAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _reset.ResetAsync(stoppingToken);
            return true;
        }
        catch (Exception e) when (e is not DemoResetRefusedException && !stoppingToken.IsCancellationRequested)
        {
            _logger.LogError(e, "Demo reset failed; trying again in {Minutes} min", _options.ResetRetryMinutes);
            return false;
        }
    }
}
