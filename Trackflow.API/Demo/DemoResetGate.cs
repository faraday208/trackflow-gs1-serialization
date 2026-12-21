namespace Trackflow.API.Demo;

/// <summary>
/// Lets the daily reset swap the database while no request is using it. Every request passes through the gate
/// (<see cref="DemoResetMiddleware"/>). When the reset closes it, new requests are refused at once (they get 503) and the
/// reset waits until the requests already running have finished; only then may it touch the database files.
/// </summary>
public sealed class DemoResetGate
{
    private readonly object _sync = new();
    private readonly TimeProvider _time;
    private int _active;
    private bool _closed;
    private TaskCompletionSource? _drained;

    public DemoResetGate(TimeProvider time)
    {
        _time = time;
    }

    public bool IsClosed
    {
        get { lock (_sync) return _closed; }
    }

    /// <summary>True when the request may run (the caller must call <see cref="Exit"/> when it ends); false while the gate is closed.</summary>
    public bool TryEnter()
    {
        lock (_sync)
        {
            if (_closed)
                return false;

            _active++;
            return true;
        }
    }

    public void Exit()
    {
        lock (_sync)
        {
            _active--;
            if (_closed && _active == 0)
                _drained?.TrySetResult();
        }
    }

    /// <summary>
    /// Closes the gate and waits for the running requests. Returns false (and reopens the gate) when they did not finish
    /// within <paramref name="drainTimeout"/>. A closed gate must be reopened with <see cref="Open"/>.
    /// </summary>
    public async Task<bool> CloseAsync(TimeSpan drainTimeout, CancellationToken cancellationToken)
    {
        Task drained;
        lock (_sync)
        {
            if (_closed)
                throw new InvalidOperationException("The gate is already closed.");

            _closed = true;
            if (_active == 0)
                return true;

            _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            drained = _drained.Task;
        }

        try
        {
            await drained.WaitAsync(drainTimeout, _time, cancellationToken);
            return true;
        }
        catch (TimeoutException)
        {
            Open();
            return false;
        }
        catch (OperationCanceledException)
        {
            Open();
            throw;
        }
    }

    public void Open()
    {
        lock (_sync)
        {
            _closed = false;
            _drained = null;
        }
    }
}
