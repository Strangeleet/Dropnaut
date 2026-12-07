namespace DropPilot.Core.Engine;

public enum StallAction
{
    None,

    /// <summary>Refresh the stream (new token and playlist) and the realtime connection.</summary>
    RefreshStream,

    /// <summary>Try another channel.</summary>
    SwitchChannel,

    /// <summary>Several channels in a row without progress: set the campaign aside and reload everything.</summary>
    Escalate,
}

public sealed record StallOptions
{
    /// <summary>Minutes without progress before refreshing the stream.</summary>
    public TimeSpan RefreshAfter { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Minutes without progress before switching channel.</summary>
    public TimeSpan SwitchAfter { get; init; } = TimeSpan.FromMinutes(6);

    /// <summary>Channels in a row without progress before setting the campaign aside.</summary>
    public int MaxStalledChannels { get; init; } = 2;
}

/// <summary>
/// Makes sure progress really advances while a channel is being watched. If minutes go by without
/// the counter moving, it escalates in stages: refresh the stream, switch channel and, if that does
/// not help either, set the campaign aside and reload the state. Each stage fires only once per
/// stall, and any real progress resets everything.
/// </summary>
public sealed class StallWatchdog
{
    private readonly StallOptions _options;
    private DateTimeOffset _lastProgressAt;
    private int _stage;
    private int _stalledChannels;
    private bool _armed;

    public StallWatchdog(StallOptions? options = null)
    {
        _options = options ?? new StallOptions();
    }

    /// <summary>Consecutive channels abandoned for lack of progress.</summary>
    public int StalledChannels => _stalledChannels;

    public bool IsArmed => _armed;

    /// <summary>Time elapsed without real progress.</summary>
    public TimeSpan IdleFor(DateTimeOffset now) => _armed ? now - _lastProgressAt : TimeSpan.Zero;

    /// <summary>Starts counting for a freshly tuned channel; keeps the earlier failed channels.</summary>
    public void WatchStarted(DateTimeOffset now)
    {
        _armed = true;
        _stage = 0;
        _lastProgressAt = now;
    }

    public void WatchStopped() => _armed = false;

    /// <summary>Called when the campaign changes: earlier failures no longer apply.</summary>
    public void ResetStrikes() => _stalledChannels = 0;

    /// <summary>The minute counter went up: all is well.</summary>
    public void Progressed(DateTimeOffset now)
    {
        _lastProgressAt = now;
        _stage = 0;
        _stalledChannels = 0;
    }

    public StallAction Evaluate(DateTimeOffset now)
    {
        if (!_armed)
        {
            return StallAction.None;
        }

        var idle = now - _lastProgressAt;
        if (_stage < 2 && idle >= _options.SwitchAfter)
        {
            _stage = 2;
            _stalledChannels++;
            if (_stalledChannels >= _options.MaxStalledChannels)
            {
                _stalledChannels = 0;
                return StallAction.Escalate;
            }

            return StallAction.SwitchChannel;
        }

        if (_stage < 1 && idle >= _options.RefreshAfter)
        {
            _stage = 1;
            return StallAction.RefreshStream;
        }

        return StallAction.None;
    }
}
