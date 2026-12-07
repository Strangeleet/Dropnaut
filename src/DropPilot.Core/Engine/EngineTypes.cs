using DropPilot.Core.Model;
using DropPilot.Core.Twitch;

namespace DropPilot.Core.Engine;

public enum EnginePhase
{
    Starting,
    LoadingInventory,
    SelectingChannel,
    Watching,
    Idle,
    Paused,
    Recovering,
    Stopped,
}

/// <summary>Why the engine is in its current phase, when the phase alone does not say it.</summary>
public enum StatusReason
{
    None,

    /// <summary>Idle: no campaign can be earned right now.</summary>
    NothingToEarn,

    /// <summary>Idle: there are campaigns to earn, but no live channel with drops for them.</summary>
    NoLiveChannels,

    /// <summary>Stopped: Twitch rejected the session.</summary>
    SessionRejected,
}

/// <summary>
/// Engine state as plain data. It carries no text on purpose: the interface turns it into a
/// message in the user's language.
/// </summary>
/// <param name="Channel">Channel being watched, when the phase is <see cref="EnginePhase.Watching"/>.</param>
/// <param name="At">
/// Moment the situation is expected to change: the next channel search, the next campaign
/// start or end, or the next retry.
/// </param>
public sealed record EngineStatus(
    EnginePhase Phase,
    StatusReason Reason = StatusReason.None,
    string? Channel = null,
    DateTimeOffset? At = null);

/// <summary>Where a progress report came from.</summary>
public enum ProgressSource
{
    None,

    /// <summary>Pushed by Twitch over the realtime connection.</summary>
    Realtime,

    /// <summary>Asked for with a query, because the realtime connection stayed silent.</summary>
    Poll,

    /// <summary>Read from a full inventory reload.</summary>
    Inventory,
}

/// <summary>What is being watched right now and what for.</summary>
/// <param name="LastMinuteAt">Moment the counter of the active drop last went up.</param>
public sealed record WatchState(
    LiveStream Stream,
    Campaign Campaign,
    Drop? ActiveDrop,
    DateTimeOffset StartedAt,
    DateTimeOffset? LastMinuteAt)
{
    /// <summary>Last time Twitch reported the progress of this watch, whether it changed or not.</summary>
    public DateTimeOffset? LastReportAt { get; init; }

    public ProgressSource LastReportSource { get; init; }

    /// <summary>When the next progress report is expected: the next realtime event or the next query.</summary>
    public DateTimeOffset NextReportAt { get; init; }

    /// <summary>The user picked this channel by hand.</summary>
    public bool IsChannelPinned { get; init; }
}

public sealed record InventorySnapshot(IReadOnlyList<Campaign> Campaigns, DateTimeOffset LoadedAt);

/// <summary>A drop changed (minutes or claim). The current values are in the drop itself.</summary>
public sealed record DropUpdate(Campaign Campaign, Drop Drop);

/// <summary>Engine timings and thresholds. The defaults are the production values.</summary>
public sealed record EngineOptions
{
    /// <summary>How often a "watch" cycle runs.</summary>
    public TimeSpan WatchInterval { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Heartbeat of the main loop while a channel is being watched.</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Heartbeat of the main loop while idle.</summary>
    public TimeSpan IdleTick { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Periodic inventory reload.</summary>
    public TimeSpan InventoryReload { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>How often to check whether a higher-priority campaign now has a channel.</summary>
    public TimeSpan BetterTargetProbe { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>While idle, how often to look for a channel again.</summary>
    public TimeSpan IdleSearch { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Twitch counts watch time in whole minutes and reports it about this often.</summary>
    public TimeSpan ProgressCadence { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>When the realtime connection stays silent this long, progress is queried instead.</summary>
    public TimeSpan ProgressPollAfter { get; init; } = TimeSpan.FromSeconds(75);

    /// <summary>Minimum time between two progress queries.</summary>
    public TimeSpan ProgressPollEvery { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long to wait for Twitch's notice before claiming a completed drop unprompted.</summary>
    public TimeSpan ClaimGrace { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>After a claim, how long to wait before reloading the inventory.</summary>
    public TimeSpan PostClaimReload { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Consecutive "watch" failures before leaving the channel.</summary>
    public int WatchFailuresBeforeSwitch { get; init; } = 5;

    public TimeSpan ChannelSetAside { get; init; } = TimeSpan.FromMinutes(30);

    public TimeSpan OfflineSetAside { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan CampaignSetAside { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>After a title or tag change, how long to wait before checking that drops are still on.</summary>
    public TimeSpan VerifyAfterBroadcastChange { get; init; } = TimeSpan.FromSeconds(30);

    public int DirectoryLimit { get; init; } = 30;

    /// <summary>How long a game's channel list is reused (several campaigns share it).</summary>
    public TimeSpan DirectoryCacheLifetime { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>Maximum number of allowed channels whose state is queried at once.</summary>
    public int RestrictedProbeLimit { get; init; } = 60;

    /// <summary>How many candidates are verified before moving on to the next campaign.</summary>
    public int ChannelsToVerify { get; init; } = 5;

    public StallOptions Stall { get; init; } = new();

    /// <summary>First wait after a loop failure (no network, Twitch down…); it grows from there.</summary>
    public TimeSpan RecoveryInitial { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Longest wait between loop retries.</summary>
    public TimeSpan RecoveryMaximum { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>Commands the interface can give the engine.</summary>
public enum EngineCommand
{
    Reload,
    Pause,
    Resume,

    /// <summary>Leave the current channel and let the engine pick another one.</summary>
    SwitchChannel,
}

internal abstract record EngineSignal;

internal sealed record RealtimeSignal(PubSubEvent Event) : EngineSignal;

internal sealed record RealtimeConnectionSignal(bool Connected) : EngineSignal;

internal sealed record WatchTickSignal(long Generation, WatchResult Result) : EngineSignal;

internal sealed record CommandSignal(EngineCommand Command) : EngineSignal;

internal sealed record PreferencesSignal(WatchPreferences Preferences) : EngineSignal;

internal sealed record AuthRejectedSignal : EngineSignal;

internal sealed record SelectChannelSignal(string CampaignId, LiveStream Stream) : EngineSignal;
