namespace DropPilot.Core.Infra;

/// <summary>Exponential backoff with random jitter and an upper bound.</summary>
public sealed class Backoff
{
    private readonly TimeSpan _initial;
    private readonly TimeSpan _maximum;
    private readonly double _factor;
    private readonly double _jitter;
    private readonly Random _random;
    private int _attempt;

    public Backoff(TimeSpan initial, TimeSpan maximum, double factor = 2.0, double jitter = 0.2, Random? random = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(initial, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, initial);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(factor, 1.0);
        ArgumentOutOfRangeException.ThrowIfNegative(jitter);
        _initial = initial;
        _maximum = maximum;
        _factor = factor;
        _jitter = jitter;
        _random = random ?? Random.Shared;
    }

    /// <summary>Number of delays handed out since the last <see cref="Reset"/>.</summary>
    public int Attempt => _attempt;

    public TimeSpan Next()
    {
        // The exponent is capped so Math.Pow does not overflow after many attempts.
        var exponent = Math.Min(_attempt, 30);
        var nominal = Math.Min(_initial.TotalMilliseconds * Math.Pow(_factor, exponent), _maximum.TotalMilliseconds);
        var spread = 1.0 + ((_random.NextDouble() * 2.0) - 1.0) * _jitter;
        _attempt++;
        var value = Math.Clamp(nominal * spread, 1.0, _maximum.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(value);
    }

    public void Reset() => _attempt = 0;
}
