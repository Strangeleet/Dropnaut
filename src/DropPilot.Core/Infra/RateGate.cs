namespace DropPilot.Core.Infra;

/// <summary>
/// Sliding-window limiter: at most <c>capacity</c> passes per <c>window</c>.
/// Used to stay within the request rate the API tolerates.
/// </summary>
public sealed class RateGate
{
    private readonly int _capacity;
    private readonly TimeSpan _window;
    private readonly TimeProvider _clock;
    private readonly Queue<long> _stamps = new();
    private readonly Lock _gate = new();

    public RateGate(int capacity, TimeSpan window, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        _capacity = capacity;
        _window = window;
        _clock = clock ?? TimeProvider.System;
    }

    public async ValueTask WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_gate)
            {
                var now = _clock.GetTimestamp();
                while (_stamps.Count > 0 && _clock.GetElapsedTime(_stamps.Peek(), now) >= _window)
                {
                    _stamps.Dequeue();
                }

                if (_stamps.Count < _capacity)
                {
                    _stamps.Enqueue(now);
                    return;
                }

                wait = _window - _clock.GetElapsedTime(_stamps.Peek(), now);
            }

            if (wait < TimeSpan.FromMilliseconds(5))
            {
                wait = TimeSpan.FromMilliseconds(5);
            }

            await Task.Delay(wait, _clock, cancellationToken).ConfigureAwait(false);
        }
    }
}
