using System.Threading.Channels;
using DropPilot.Core.Infra;
using DropPilot.Core.Model;
using DropPilot.Core.Twitch;

namespace DropPilot.Core.Engine;

/// <summary>
/// The engine that earns drops. A single loop processes, in order, everything that happens
/// (realtime events, "watch" results, commands from the interface and timers), so the state is
/// only touched from one place and there are no races. On every pass it works out from scratch
/// what should be watched and corrects the difference; that way a lost event or a one-off
/// failure cannot leave the engine stuck in a wrong state.
/// </summary>
public sealed class WatchEngine
{
    private readonly ITwitchApi _api;
    private readonly IRealtimeFeed _realtime;
    private readonly Func<IStreamWatcher> _watcherFactory;
    private readonly string _userId;
    private readonly IActivityLog _log;
    private readonly TimeProvider _clock;
    private readonly EngineOptions _options;
    private readonly StallWatchdog _watchdog;
    private readonly Channel<EngineSignal> _signals =
        Channel.CreateUnbounded<EngineSignal>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Dictionary<string, (Campaign Campaign, Drop Drop)> _drops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _channelsSetAside = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _campaignsSetAside = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ClaimAttempt> _claims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<LiveStream> Streams)> _directoryCache = new(StringComparer.Ordinal);

    // Channel the user picked by hand for a campaign (campaign id → channel).
    private readonly Dictionary<string, ChannelRef> _preferredChannels = new(StringComparer.Ordinal);

    private WatchPreferences _preferences;
    private IReadOnlyList<Campaign> _campaigns = [];
    private IReadOnlyList<Campaign> _plan = [];
    private string _planSignature = string.Empty;
    private EngineStatus _status = new(EnginePhase.Starting);
    private CancellationToken _runToken;

    private bool _loaded;
    private bool _reloadRequested = true;
    private bool _searchRequested = true;
    private bool _forceReselect;
    private bool _paused;
    private bool _runAgain;
    private bool _authRejected;
    private DateTimeOffset _nextReloadAt;
    private DateTimeOffset _nextSearchAt;
    private DateTimeOffset _lastUnknownDropAt;
    private SelectChannelSignal? _channelRequest;

    private WatchState? _watch;
    private IStreamWatcher? _watcher;
    private CancellationTokenSource? _pumpCancellation;
    private long _generation;
    private int _watchFailures;
    private bool _watchConfirmed;
    private DateTimeOffset? _lastRealtimeProgressAt;
    private DateTimeOffset _lastProgressPollAt;
    private DateTimeOffset? _verifyWatchAt;
    private DateTimeOffset _lastViewersEmitAt;

    public WatchEngine(
        ITwitchApi api,
        IRealtimeFeed realtime,
        Func<IStreamWatcher> watcherFactory,
        string userId,
        WatchPreferences preferences,
        IActivityLog log,
        EngineOptions? options = null,
        TimeProvider? clock = null)
    {
        _api = api;
        _realtime = realtime;
        _watcherFactory = watcherFactory;
        _userId = userId;
        _preferences = preferences;
        _log = log;
        _options = options ?? new EngineOptions();
        _clock = clock ?? TimeProvider.System;
        _watchdog = new StallWatchdog(_options.Stall);
    }

    // Events fire on the engine's thread; the interface must forward them to its own.
    public event Action<EngineStatus>? StatusChanged;

    public event Action<InventorySnapshot>? InventoryLoaded;

    /// <summary>Queue of campaigns to earn, in order.</summary>
    public event Action<IReadOnlyList<Campaign>>? PlanChanged;

    public event Action<WatchState?>? WatchingChanged;

    public event Action<DropUpdate>? DropUpdated;

    public event Action<DropUpdate>? DropClaimed;

    public event Action<bool>? RealtimeChanged;

    /// <summary>Twitch rejected the token; the engine stops until there is a new session.</summary>
    public event Action? SessionRejected;

    public EngineStatus Status => _status;

    public EngineOptions Options => _options;

    public void Send(EngineCommand command) => _signals.Writer.TryWrite(new CommandSignal(command));

    public void UpdatePreferences(WatchPreferences preferences) => _signals.Writer.TryWrite(new PreferencesSignal(preferences));

    /// <summary>
    /// Asks to watch a specific channel for a campaign. The engine keeps preferring that channel
    /// for the campaign while it stays live and keeps giving progress.
    /// </summary>
    public void WatchChannel(Campaign campaign, LiveStream stream) =>
        _signals.Writer.TryWrite(new SelectChannelSignal(campaign.Id, stream));

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Everything the engine starts (realtime, playback) hangs off this token, so nothing keeps
        // working in the background once the loop exits, whatever the reason.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _runToken = lifetime.Token;
        _realtime.EventReceived += OnRealtimeEvent;
        _realtime.ConnectionChanged += OnRealtimeConnection;
        _realtime.AuthorizationRejected += OnRealtimeAuthRejected;
        _realtime.SetTopics(UserTopics());
        var realtimeTask = _realtime.RunAsync(lifetime.Token);
        var recovery = new Backoff(_options.RecoveryInitial, _options.RecoveryMaximum);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await CycleAsync(cancellationToken).ConfigureAwait(false);
                    recovery.Reset();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (TwitchAuthException exception)
                {
                    _log.Error("Twitch rejected the session. You need to sign in again.", exception.Message);
                    StopWatching();
                    SetStatus(EnginePhase.Stopped, StatusReason.SessionRejected);
                    SessionRejected?.Invoke();
                    return;
                }
                catch (Exception exception)
                {
                    // Nothing may bring the loop down: log it, wait and try again, reloading the
                    // state from scratch.
                    var delay = recovery.Next();
                    var expected = exception is TwitchUnavailableException or GqlException or HttpRequestException or TimeoutException or IOException;
                    if (expected)
                    {
                        _log.Warn($"No response from Twitch; retrying in {delay.TotalSeconds:0} s.", exception);
                    }
                    else
                    {
                        _log.Error($"Unexpected engine error; retrying in {delay.TotalSeconds:0} s.", exception.ToString());
                    }

                    SetStatus(EnginePhase.Recovering, at: _clock.GetUtcNow() + delay);
                    _reloadRequested = true;
                    try
                    {
                        await Task.Delay(delay, _clock, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            StopWatching();
            _realtime.EventReceived -= OnRealtimeEvent;
            _realtime.ConnectionChanged -= OnRealtimeConnection;
            _realtime.AuthorizationRejected -= OnRealtimeAuthRejected;
            await lifetime.CancelAsync().ConfigureAwait(false);
            await realtimeTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (_status.Phase != EnginePhase.Stopped)
            {
                SetStatus(EnginePhase.Stopped);
            }
        }
    }

    private void OnRealtimeEvent(PubSubEvent realtimeEvent) => _signals.Writer.TryWrite(new RealtimeSignal(realtimeEvent));

    private void OnRealtimeConnection(bool connected) => _signals.Writer.TryWrite(new RealtimeConnectionSignal(connected));

    private void OnRealtimeAuthRejected() => _signals.Writer.TryWrite(new AuthRejectedSignal());

    // ───────────────────────────── Main loop ─────────────────────────────

    private async Task CycleAsync(CancellationToken cancellationToken)
    {
        _runAgain = false;
        var now = _clock.GetUtcNow();

        if (_paused)
        {
            if (_watch is not null)
            {
                StopWatching();
            }

            _channelRequest = null;
            SetStatus(EnginePhase.Paused);
            await DrainSignalsAsync(TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!_loaded || _reloadRequested || _authRejected || now >= _nextReloadAt)
        {
            await ReloadInventoryAsync(cancellationToken).ConfigureAwait(false);
            now = _clock.GetUtcNow();
        }

        await ProcessClaimsAsync(now, cancellationToken).ConfigureAwait(false);
        RefreshPlan(now);
        await ReconcileAsync(now, cancellationToken).ConfigureAwait(false);

        if (_watch is not null)
        {
            await SuperviseAsync(_clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }

        if (_runAgain)
        {
            return;
        }

        await DrainSignalsAsync(ComputeWait(_clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);
    }

    private TimeSpan ComputeWait(DateTimeOffset now)
    {
        var next = now + (_watch is not null ? _options.Tick : _options.IdleTick);

        void Sooner(DateTimeOffset moment)
        {
            if (moment < next)
            {
                next = moment;
            }
        }

        Sooner(_nextReloadAt);
        if (_watch is null && _plan.Count > 0)
        {
            Sooner(_nextSearchAt);
        }

        if (_watch is { } watch)
        {
            // Progress queries run on time, so the interface can announce when the next one is due.
            Sooner(NextPollAt(watch));
        }

        if (_verifyWatchAt is { } verify)
        {
            Sooner(verify);
        }

        foreach (var attempt in _claims.Values)
        {
            if (attempt.NextAt > now)
            {
                Sooner(attempt.NextAt);
            }
        }

        var wait = next - now;
        return wait < TimeSpan.FromMilliseconds(250) ? TimeSpan.FromMilliseconds(250) : wait;
    }

    /// <summary>Waits for something to arrive (or for the deadline) and processes everything queued.</summary>
    private async Task DrainSignalsAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(wait);
            try
            {
                if (!await _signals.Reader.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }

        while (_signals.Reader.TryRead(out var signal))
        {
            Handle(signal, _clock.GetUtcNow());
        }
    }

    private void Handle(EngineSignal signal, DateTimeOffset now)
    {
        switch (signal)
        {
            case RealtimeSignal { Event: var realtimeEvent }:
                HandleRealtime(realtimeEvent, now);
                break;
            case WatchTickSignal tick:
                HandleWatchTick(tick, now);
                break;
            case RealtimeConnectionSignal { Connected: var connected }:
                RealtimeChanged?.Invoke(connected);
                break;
            case PreferencesSignal { Preferences: var preferences }:
                _preferences = preferences;
                _searchRequested = true;
                _log.Info("Preferences updated; working out the plan again.");
                break;
            case AuthRejectedSignal:
                // The next pass reloads the inventory; if the token is bad, that is where it shows.
                _authRejected = true;
                break;
            case SelectChannelSignal request:
                _channelRequest = request;
                break;
            case CommandSignal { Command: var command }:
                HandleCommand(command, now);
                break;
        }
    }

    private void HandleCommand(EngineCommand command, DateTimeOffset now)
    {
        switch (command)
        {
            case EngineCommand.Reload:
                _reloadRequested = true;
                _searchRequested = true;
                break;
            case EngineCommand.Pause:
                if (!_paused)
                {
                    _paused = true;
                    _log.Info("Paused.");
                }

                break;
            case EngineCommand.Resume:
                if (_paused)
                {
                    _paused = false;
                    _searchRequested = true;
                    _reloadRequested = true;
                    _log.Info("Resumed.");
                }

                break;
            case EngineCommand.SwitchChannel:
                if (_watch is { } watch)
                {
                    _channelsSetAside[watch.Stream.ChannelId] = now + _options.ChannelSetAside;
                    _preferredChannels.Remove(watch.Campaign.Id);
                    _forceReselect = true;
                    _log.Info($"Channel switch requested: leaving {watch.Stream.Channel.Name}.");
                }

                break;
        }
    }

    // ───────────────────────────── Inventory and plan ─────────────────────────────

    private async Task ReloadInventoryAsync(CancellationToken cancellationToken)
    {
        if (_watch is null)
        {
            SetStatus(EnginePhase.LoadingInventory);
        }

        var campaigns = await _api.GetCampaignsAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();

        var progressed = false;
        if (_watch is { } watching)
        {
            // If the inventory brings more minutes than were known, there was real progress.
            var fresh = campaigns.FirstOrDefault(c => c.Id == watching.Campaign.Id);
            if (fresh is not null)
            {
                foreach (var drop in fresh.Drops)
                {
                    if (watching.Campaign.FindDrop(drop.Id) is { } old && drop.CurrentMinutes > old.CurrentMinutes)
                    {
                        progressed = true;
                    }
                }
            }
        }

        _campaigns = campaigns;
        _drops.Clear();
        foreach (var campaign in campaigns)
        {
            foreach (var drop in campaign.Drops)
            {
                _drops[drop.Id] = (campaign, drop);
            }
        }

        foreach (var stale in _claims.Keys.Where(id => !_drops.ContainsKey(id)).ToList())
        {
            _claims.Remove(stale);
        }

        _loaded = true;
        _reloadRequested = false;
        _authRejected = false;
        _nextReloadAt = now + _options.InventoryReload;
        if (CampaignRules.NextBoundary(campaigns, now, _preferences) is { } boundary && boundary + TimeSpan.FromSeconds(5) < _nextReloadAt)
        {
            // Right when something starts or ends is when fresh data matters.
            _nextReloadAt = boundary + TimeSpan.FromSeconds(5);
        }

        var active = campaigns.Count(c => CampaignRules.IsActive(c, now));
        var earnable = campaigns.Count(c => CampaignRules.CanEarn(c, now, _preferences));
        _log.Info($"Inventory loaded: {campaigns.Count} campaigns ({active} active, {earnable} with drops left to earn).");
        InventoryLoaded?.Invoke(new InventorySnapshot(campaigns, now));

        if (_watch is { } watch)
        {
            var rebound = campaigns.FirstOrDefault(c => c.Id == watch.Campaign.Id);
            if (rebound is null)
            {
                _log.Info($"Campaign \"{watch.Campaign.Name}\" is no longer available.");
                InvalidateWatch();
            }
            else
            {
                if (progressed)
                {
                    _watchdog.Progressed(now);
                }

                SetWatch(watch with
                {
                    Campaign = rebound,
                    ActiveDrop = CampaignRules.ActiveDrop(rebound, now),
                    LastMinuteAt = progressed ? now : watch.LastMinuteAt,
                    LastReportAt = now,
                    LastReportSource = ProgressSource.Inventory,
                });
            }
        }
    }

    private void RefreshPlan(DateTimeOffset now)
    {
        Expire(_channelsSetAside, now);
        Expire(_campaignsSetAside, now);
        _plan = CampaignPlanner.Plan(_campaigns, _preferences, now, c => _campaignsSetAside.ContainsKey(c.Id));
        var signature = string.Join('|', _plan.Select(static c => c.Id));
        if (signature != _planSignature)
        {
            _planSignature = signature;
            _searchRequested = true;
            PlanChanged?.Invoke(_plan);
        }
    }

    private static void Expire(Dictionary<string, DateTimeOffset> entries, DateTimeOffset now)
    {
        if (entries.Count == 0)
        {
            return;
        }

        foreach (var key in entries.Where(p => p.Value <= now).Select(static p => p.Key).ToList())
        {
            entries.Remove(key);
        }
    }

    // ───────────────────────────── Claims ─────────────────────────────

    private async Task ProcessClaimsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var campaign in _campaigns)
        {
            if (CampaignRules.IsUpcoming(campaign, now))
            {
                continue;
            }

            foreach (var drop in campaign.Drops)
            {
                if (!CampaignRules.IsClaimable(campaign, drop, now))
                {
                    continue;
                }

                if (!_claims.TryGetValue(drop.Id, out var attempt))
                {
                    attempt = new ClaimAttempt(now);
                    _claims[drop.Id] = attempt;
                }

                if (now < attempt.NextAt)
                {
                    continue;
                }

                var claimId = drop.ClaimId;
                if (claimId is null)
                {
                    // Twitch usually sends the claim id a few seconds after the drop completes.
                    // If it does not, the id is built from what is already known.
                    var graceEnds = attempt.FirstSeenAt + _options.ClaimGrace;
                    if (now < graceEnds)
                    {
                        attempt.NextAt = graceEnds;
                        continue;
                    }

                    claimId = $"{_userId}#{campaign.Id}#{drop.Id}";
                }

                var result = await _api.ClaimDropAsync(claimId, cancellationToken).ConfigureAwait(false);
                now = _clock.GetUtcNow();
                if (result == ClaimResult.Failed)
                {
                    attempt.Failures++;
                    var minutes = Math.Min(30, 1 << Math.Min(attempt.Failures - 1, 5));
                    attempt.NextAt = now + TimeSpan.FromMinutes(minutes);
                    if (attempt.Failures == 1)
                    {
                        _log.Warn($"Could not claim \"{drop.RewardText}\" ({campaign.Game.Name}); it will be retried.");
                    }

                    continue;
                }

                _claims.Remove(drop.Id);
                drop.IsClaimed = true;
                drop.CurrentMinutes = drop.RequiredMinutes;
                _log.Success(
                    $"Drop claimed: {drop.RewardText} — {campaign.Game.Name} ({campaign.ClaimedDrops}/{campaign.Drops.Count}).");
                var update = new DropUpdate(campaign, drop);
                DropUpdated?.Invoke(update);
                DropClaimed?.Invoke(update);

                // Twitch takes a few seconds to enable the next drop; reload shortly after.
                var soon = now + _options.PostClaimReload;
                if (soon < _nextReloadAt)
                {
                    _nextReloadAt = soon;
                }

                if (_watch is { } watch && watch.Campaign.Id == campaign.Id)
                {
                    SetWatch(watch with { ActiveDrop = CampaignRules.ActiveDrop(campaign, now) });
                }
            }
        }
    }

    // ───────────────────────────── Choosing a channel ─────────────────────────────

    /// <summary>Compares what is being watched with what the plan says and corrects the difference.</summary>
    private async Task ReconcileAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_channelRequest is { } request)
        {
            _channelRequest = null;
            if (TryHonorChannelRequest(request, now))
            {
                return;
            }
        }

        var currentRank = -1;
        if (_watch is { } watch)
        {
            currentRank = RankOf(watch.Campaign);
            if (currentRank < 0)
            {
                // The campaign being watched has nothing left to earn. If another one from the
                // plan works on the same channel, keep going there without cutting playback.
                var alternative = _plan.FirstOrDefault(c => CampaignRules.CanEarnOn(c, watch.Stream));
                if (alternative is not null && !_forceReselect)
                {
                    _log.Info($"\"{watch.Campaign.Name}\" is done; continuing with \"{alternative.Name}\" on {watch.Stream.Channel.Name}.");
                    _watchdog.ResetStrikes();
                    _watchdog.WatchStarted(now);
                    SetWatch(watch with { Campaign = alternative, ActiveDrop = CampaignRules.ActiveDrop(alternative, now) });
                    currentRank = RankOf(alternative);
                }
                else
                {
                    if (alternative is null)
                    {
                        _log.Info($"Nothing left to earn on {watch.Stream.Channel.Name}.");
                    }

                    StopWatching();
                    _searchRequested = true;
                }
            }
        }

        var watching = _watch is not null;
        bool search;
        if (_forceReselect)
        {
            search = true;
        }
        else if (!watching)
        {
            search = _plan.Count > 0 && (_searchRequested || now >= _nextSearchAt);
        }
        else
        {
            // Something better is only looked for when there are campaigns ahead of the current one.
            search = currentRank > 0 && (_searchRequested || now >= _nextSearchAt);
        }

        if (!search)
        {
            if (!watching)
            {
                ReportIdle(now);
            }
            else
            {
                _searchRequested = false;
            }

            return;
        }

        var forced = _forceReselect;
        _forceReselect = false;
        _searchRequested = false;
        if (forced)
        {
            _directoryCache.Clear();
        }

        var limit = watching && !forced ? currentRank : _plan.Count;
        if (!watching)
        {
            SetStatus(EnginePhase.SelectingChannel);
        }

        for (var i = 0; i < limit; i++)
        {
            var campaign = _plan[i];
            var stream = await FindStreamAsync(campaign, now, cancellationToken).ConfigureAwait(false);
            if (stream is null)
            {
                continue;
            }

            StartWatching(campaign, stream, _clock.GetUtcNow());
            _nextSearchAt = _clock.GetUtcNow() + _options.BetterTargetProbe;
            return;
        }

        now = _clock.GetUtcNow();
        if (_watch is not null)
        {
            _nextSearchAt = now + _options.BetterTargetProbe;
            if (forced)
            {
                _log.Info("No other channel is available right now; keeping the current one.");
                _watchdog.WatchStarted(now);
            }

            return;
        }

        _nextSearchAt = now + _options.IdleSearch;
        ReportIdle(now);
    }

    /// <summary>Starts watching the channel the user picked, if it is still valid for the campaign.</summary>
    private bool TryHonorChannelRequest(SelectChannelSignal request, DateTimeOffset now)
    {
        var campaign = _plan.FirstOrDefault(c => c.Id == request.CampaignId);
        if (campaign is null || !CampaignRules.CanEarnOn(campaign, request.Stream))
        {
            _log.Info($"{request.Stream.Channel.Name} cannot be used for that campaign right now.");
            return false;
        }

        _channelsSetAside.Remove(request.Stream.ChannelId);
        _preferredChannels[campaign.Id] = request.Stream.Channel;
        _forceReselect = false;
        _searchRequested = false;
        if (_watch?.Stream.ChannelId != request.Stream.ChannelId)
        {
            _log.Info($"Channel picked by hand: {request.Stream.Channel.Name} for \"{campaign.Name}\".");
        }

        StartWatching(campaign, request.Stream, now);
        _nextSearchAt = now + _options.BetterTargetProbe;
        return true;
    }

    private void ReportIdle(DateTimeOffset now)
    {
        if (_plan.Count == 0)
        {
            SetStatus(EnginePhase.Idle, StatusReason.NothingToEarn, at: CampaignRules.NextBoundary(_campaigns, now, _preferences));
        }
        else
        {
            SetStatus(EnginePhase.Idle, StatusReason.NoLiveChannels, at: _nextSearchAt);
        }
    }

    private int RankOf(Campaign campaign)
    {
        for (var i = 0; i < _plan.Count; i++)
        {
            if (_plan[i].Id == campaign.Id)
            {
                return i;
            }
        }

        return -1;
    }

    private async Task<LiveStream?> FindStreamAsync(Campaign campaign, DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<LiveStream> directory = [];
        if (!campaign.Game.IsSpecial)
        {
            // Several campaigns of the same game share the result for a moment.
            if (_directoryCache.TryGetValue(campaign.Game.Id, out var cached) && now - cached.At < _options.DirectoryCacheLifetime)
            {
                directory = cached.Streams;
            }
            else
            {
                directory = await _api.GetDropsStreamsAsync(campaign.Game, _options.DirectoryLimit, cancellationToken).ConfigureAwait(false);
                _directoryCache[campaign.Game.Id] = (now, directory);
            }
        }

        var ranked = await ChannelPicker
            .FindLiveAsync(_api, campaign, _options, cancellationToken, directory, IsChannelSetAside)
            .ConfigureAwait(false);

        if (_preferredChannels.TryGetValue(campaign.Id, out var preferred))
        {
            var chosen = ranked.FirstOrDefault(stream => stream.ChannelId == preferred.Id);
            if (chosen is not null)
            {
                ranked = [chosen, .. ranked.Where(stream => stream.ChannelId != preferred.Id)];
            }
            else
            {
                _preferredChannels.Remove(campaign.Id);
                _log.Info($"{preferred.Name} is not available for \"{campaign.Name}\" any more; back to choosing the channel automatically.");
            }
        }

        foreach (var stream in ranked.Take(_options.ChannelsToVerify))
        {
            if (_preferences.VerifyChannelDrops)
            {
                var offered = await _api.GetAvailableCampaignIdsAsync(stream.ChannelId, cancellationToken).ConfigureAwait(false);
                if (offered is not null && !offered.Contains(campaign.Id))
                {
                    _log.Debug($"{stream.Channel.Name} does not offer \"{campaign.Name}\"; skipped.");
                    continue;
                }
            }

            return stream;
        }

        return null;

        bool IsChannelSetAside(string channelId) =>
            _channelsSetAside.TryGetValue(channelId, out var until) && until > now;
    }

    // ───────────────────────────── Watching a channel ─────────────────────────────

    private void StartWatching(Campaign campaign, LiveStream stream, DateTimeOffset now)
    {
        var previous = _watch;
        if (previous is not null && previous.Stream.ChannelId == stream.ChannelId)
        {
            if (previous.Campaign.Id != campaign.Id)
            {
                _watchdog.ResetStrikes();
                _log.Info($"Moving on to \"{campaign.Name}\" without changing channel ({stream.Channel.Name}).");
            }

            _watchdog.WatchStarted(now);
            SetWatch(previous with { Stream = stream, Campaign = campaign, ActiveDrop = CampaignRules.ActiveDrop(campaign, now) });
            SetStatus(EnginePhase.Watching, channel: stream.Channel.Name);
            return;
        }

        if (previous is null || previous.Campaign.Id != campaign.Id)
        {
            _watchdog.ResetStrikes();
        }

        StopPump();
        _generation++;
        _watchFailures = 0;
        _watchConfirmed = false;
        _lastRealtimeProgressAt = null;
        _lastProgressPollAt = now;
        _verifyWatchAt = null;
        _watchdog.WatchStarted(now);
        _watcher = _watcherFactory();
        _realtime.SetTopics([
            .. UserTopics(),
            PubSubTopics.StreamState(stream.ChannelId),
            PubSubTopics.StreamUpdate(stream.ChannelId),
        ]);

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_runToken);
        _pumpCancellation = cancellation;
        var generation = _generation;
        var watcher = _watcher;
        var login = stream.Channel.Login;
        _ = Task.Run(() => PumpAsync(generation, watcher, login, cancellation.Token), CancellationToken.None);

        var game = stream.GameName ?? campaign.Game.Name;
        _log.Info($"Watching {stream.Channel.Name} ({game}) for \"{campaign.Name}\".");
        SetWatch(new WatchState(stream, campaign, CampaignRules.ActiveDrop(campaign, now), now, null));
        SetStatus(EnginePhase.Watching, channel: stream.Channel.Name);
    }

    /// <summary>Runs the "watch" cycle at regular intervals, outside the main loop.</summary>
    private async Task PumpAsync(long generation, IStreamWatcher watcher, string login, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var started = _clock.GetTimestamp();
                WatchResult result;
                try
                {
                    result = await watcher.WatchOnceAsync(login, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (TwitchAuthException exception)
                {
                    // The main loop will check the session; meanwhile it counts as a failure.
                    _signals.Writer.TryWrite(new AuthRejectedSignal());
                    result = new WatchResult(WatchStatus.Failed, Detail: exception.Message);
                }
                catch (Exception exception)
                {
                    result = new WatchResult(WatchStatus.Failed, Detail: exception.Message);
                }

                _signals.Writer.TryWrite(new WatchTickSignal(generation, result));
                var delay = _options.WatchInterval - _clock.GetElapsedTime(started);
                if (delay < TimeSpan.FromSeconds(1))
                {
                    delay = TimeSpan.FromSeconds(1);
                }

                await Task.Delay(delay, _clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StopPump()
    {
        if (_pumpCancellation is { } cancellation)
        {
            _pumpCancellation = null;
            cancellation.Cancel();
            cancellation.Dispose();
        }

        _watcher = null;
    }

    private void StopWatching()
    {
        StopPump();
        _generation++;
        _watchdog.WatchStopped();
        _verifyWatchAt = null;
        if (_watch is not null)
        {
            _watch = null;
            _realtime.SetTopics(UserTopics());
            WatchingChanged?.Invoke(null);
        }
    }

    /// <summary>What was being watched stopped being useful: drop it and look for something else right away.</summary>
    private void InvalidateWatch()
    {
        StopWatching();
        // What was known about live channels has just been proven wrong.
        _directoryCache.Clear();
        _searchRequested = true;
        _runAgain = true;
    }

    private void SetWatch(WatchState state)
    {
        _watch = state with
        {
            NextReportAt = NextReportAt(state, _clock.GetUtcNow()),
            IsChannelPinned = _preferredChannels.TryGetValue(state.Campaign.Id, out var preferred) && preferred.Id == state.Stream.ChannelId,
        };
        WatchingChanged?.Invoke(_watch);
    }

    /// <summary>When the next progress query is due if the realtime connection stays silent.</summary>
    private DateTimeOffset NextPollAt(WatchState watch)
    {
        var afterSilence = (_lastRealtimeProgressAt ?? watch.StartedAt) + _options.ProgressPollAfter;
        var afterLastPoll = _lastProgressPollAt + _options.ProgressPollEvery;
        return afterSilence > afterLastPoll ? afterSilence : afterLastPoll;
    }

    /// <summary>When the next progress report is expected, whichever way it arrives.</summary>
    private DateTimeOffset NextReportAt(WatchState watch, DateTimeOffset now)
    {
        var poll = NextPollAt(watch);
        if (_lastRealtimeProgressAt is { } realtime)
        {
            var expected = realtime + _options.ProgressCadence;
            if (expected > now && expected < poll)
            {
                return expected;
            }
        }

        return poll;
    }

    private string[] UserTopics() =>
        [PubSubTopics.UserDrops(_userId), PubSubTopics.UserNotifications(_userId)];

    private void HandleWatchTick(WatchTickSignal tick, DateTimeOffset now)
    {
        if (tick.Generation != _generation || _watch is not { } watch)
        {
            return;
        }

        switch (tick.Result.Status)
        {
            case WatchStatus.Ok:
                _watchFailures = 0;
                if (!_watchConfirmed)
                {
                    _watchConfirmed = true;
                    _log.Debug($"Playback of {watch.Stream.Channel.Name} is running ({tick.Result.Segments} segments).");
                }

                break;
            case WatchStatus.Offline:
                _log.Info($"{watch.Stream.Channel.Name} went offline; looking for another channel.");
                _channelsSetAside[watch.Stream.ChannelId] = now + _options.OfflineSetAside;
                InvalidateWatch();
                break;
            case WatchStatus.Failed:
                _watchFailures++;
                _log.Debug($"Could not watch {watch.Stream.Channel.Name} ({_watchFailures}): {tick.Result.Detail}");
                if (_watchFailures >= _options.WatchFailuresBeforeSwitch)
                {
                    _log.Warn($"{watch.Stream.Channel.Name} cannot be played ({tick.Result.Detail}); looking for another channel.");
                    _channelsSetAside[watch.Stream.ChannelId] = now + _options.OfflineSetAside;
                    InvalidateWatch();
                }

                break;
        }
    }

    // ───────────────────────────── Realtime ─────────────────────────────

    private void HandleRealtime(PubSubEvent realtimeEvent, DateTimeOffset now)
    {
        switch (realtimeEvent)
        {
            case DropProgressEvent progress:
                ApplyProgress(progress.DropId, progress.CurrentMinutes, now, ProgressSource.Realtime);
                break;

            case DropClaimReadyEvent claim:
                if (_drops.TryGetValue(claim.DropId, out var entry))
                {
                    entry.Drop.ClaimId = claim.DropInstanceId;
                    entry.Drop.CurrentMinutes = entry.Drop.RequiredMinutes;
                    DropUpdated?.Invoke(new DropUpdate(entry.Campaign, entry.Drop));
                    if (_claims.TryGetValue(claim.DropId, out var attempt))
                    {
                        attempt.NextAt = now;
                    }

                    if (_watch is not null && IsEarnedHere(entry.Campaign))
                    {
                        _watchdog.Progressed(now);
                    }
                }
                else
                {
                    _reloadRequested = true;
                }

                _runAgain = true;
                break;

            case StreamDownEvent down when _watch is { } watch && watch.Stream.ChannelId == down.ChannelId:
                _log.Info($"{watch.Stream.Channel.Name} ended the stream; looking for another channel.");
                _channelsSetAside[down.ChannelId] = now + _options.OfflineSetAside;
                InvalidateWatch();
                break;

            case ViewerCountEvent viewers when _watch is { } watch && watch.Stream.ChannelId == viewers.ChannelId:
                _watch = watch with { Stream = watch.Stream with { Viewers = viewers.Viewers } };
                if (now - _lastViewersEmitAt >= TimeSpan.FromSeconds(30))
                {
                    _lastViewersEmitAt = now;
                    WatchingChanged?.Invoke(_watch);
                }

                break;

            case BroadcastChangedEvent change when _watch is { } watch && watch.Stream.ChannelId == change.ChannelId:
                HandleBroadcastChange(watch, change, now);
                break;

            case NotificationEvent { IsDropReward: true }:
                _reloadRequested = true;
                _runAgain = true;
                break;
        }
    }

    private void HandleBroadcastChange(WatchState watch, BroadcastChangedEvent change, DateTimeOffset now)
    {
        if (change.NewGameId is { Length: > 0 } gameId && gameId != watch.Stream.GameId)
        {
            var updated = watch.Stream with { GameId = gameId, GameName = change.NewGameName ?? watch.Stream.GameName };
            if (!CampaignRules.CanEarnOn(watch.Campaign, updated))
            {
                _log.Info($"{watch.Stream.Channel.Name} switched game to {change.NewGameName ?? "another one"}; looking for another channel.");
                _channelsSetAside[watch.Stream.ChannelId] = now + _options.OfflineSetAside;
                InvalidateWatch();
                return;
            }

            SetWatch(watch with { Stream = updated });
        }

        // A title or tag change may mean drops were turned off.
        _verifyWatchAt = now + _options.VerifyAfterBroadcastChange;
    }

    private bool IsEarnedHere(Campaign campaign) =>
        _watch is { } watch && (campaign.Id == watch.Campaign.Id || CampaignRules.CanEarnOn(campaign, watch.Stream));

    /// <summary>
    /// Records a progress report. Returns true when the report is about what is being watched
    /// right now (as opposed to an unknown drop or another game).
    /// </summary>
    private bool ApplyProgress(string dropId, int minutes, DateTimeOffset now, ProgressSource source)
    {
        if (!_drops.TryGetValue(dropId, out var entry))
        {
            // Progress of a drop nobody knows about: probably a campaign that has just started.
            if (now - _lastUnknownDropAt > TimeSpan.FromMinutes(5))
            {
                _lastUnknownDropAt = now;
                _reloadRequested = true;
            }

            return false;
        }

        var (campaign, drop) = entry;
        if (drop.IsClaimed)
        {
            return false;
        }

        var before = drop.CurrentMinutes;
        var value = Math.Clamp(minutes, 0, drop.RequiredMinutes);
        var delta = value - before;
        drop.CurrentMinutes = value;
        DropUpdated?.Invoke(new DropUpdate(campaign, drop));

        if (delta > 0)
        {
            // Drops of one campaign that have no preconditions share a clock: what advances one
            // advances them all. A drop is never considered complete by inference; only its own
            // notice or the inventory confirms that.
            if (drop.PreconditionIds.Count == 0)
            {
                foreach (var sibling in campaign.Drops)
                {
                    if (ReferenceEquals(sibling, drop) || sibling.IsClaimed || sibling.PreconditionIds.Count != 0 ||
                        sibling.RequiredMinutes <= 0 || sibling.IsWatchComplete || sibling.StartsAt > now || sibling.EndsAt <= now)
                    {
                        continue;
                    }

                    var inferred = Math.Min(sibling.RequiredMinutes - 1, sibling.CurrentMinutes + delta);
                    if (inferred > sibling.CurrentMinutes)
                    {
                        sibling.CurrentMinutes = inferred;
                        DropUpdated?.Invoke(new DropUpdate(campaign, sibling));
                    }
                }
            }

            _log.Debug($"Progress ({(source == ProgressSource.Realtime ? "realtime" : "query")}): {drop.RewardText} {value}/{drop.RequiredMinutes} min.");
        }

        if (_watch is not { } watch)
        {
            return false;
        }

        if (!IsEarnedHere(campaign))
        {
            // Progress of another game (for example, another session open with the same account):
            // it shows in the inventory, but does not count for the current channel.
            return false;
        }

        if (delta > 0)
        {
            _watchdog.Progressed(now);
        }

        var target = watch.Campaign;
        if (campaign.Id != target.Id)
        {
            // Twitch decides which campaign advances when several qualify on the same channel.
            _log.Info($"Twitch is counting \"{campaign.Name}\" on this channel; following that campaign.");
            target = campaign;
        }

        if (source == ProgressSource.Realtime)
        {
            // Only a report about this watch proves that realtime progress is flowing for it.
            _lastRealtimeProgressAt = now;
        }

        SetWatch(watch with
        {
            Campaign = target,
            ActiveDrop = CampaignRules.ActiveDrop(target, now),
            LastMinuteAt = delta > 0 || watch.LastMinuteAt is null ? now : watch.LastMinuteAt,
            LastReportAt = now,
            LastReportSource = source,
        });

        if (drop.IsWatchComplete)
        {
            _runAgain = true;
        }

        return true;
    }

    // ───────────────────────────── Supervision ─────────────────────────────

    /// <summary>Progress fallback by query, channel verification and stall watchdog.</summary>
    private async Task SuperviseAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_watch is not { } watch)
        {
            return;
        }

        if (now >= NextPollAt(watch))
        {
            _lastProgressPollAt = now;
            var session = await _api.GetCurrentDropAsync(watch.Stream.ChannelId, cancellationToken).ConfigureAwait(false);
            now = _clock.GetUtcNow();
            var applied = session is not null && ApplyProgress(session.DropId, session.CurrentMinutes, now, ProgressSource.Poll);
            if (_watch is null)
            {
                return;
            }

            if (!applied)
            {
                // Nothing new to show, but the time of the next query did change.
                SetWatch(_watch);
            }

            watch = _watch;
        }

        if (_verifyWatchAt is { } verifyAt && now >= verifyAt)
        {
            _verifyWatchAt = null;
            var offered = await _api.GetAvailableCampaignIdsAsync(watch.Stream.ChannelId, cancellationToken).ConfigureAwait(false);
            now = _clock.GetUtcNow();
            if (offered is not null && !offered.Contains(watch.Campaign.Id))
            {
                var other = _plan.FirstOrDefault(c => offered.Contains(c.Id) && CampaignRules.CanEarnOn(c, watch.Stream));
                if (other is null)
                {
                    _log.Info($"{watch.Stream.Channel.Name} no longer offers drops for \"{watch.Campaign.Name}\"; looking for another channel.");
                    _channelsSetAside[watch.Stream.ChannelId] = now + _options.ChannelSetAside;
                    InvalidateWatch();
                    return;
                }

                SetWatch(watch with { Campaign = other, ActiveDrop = CampaignRules.ActiveDrop(other, now) });
                watch = _watch!;
            }
        }

        switch (_watchdog.Evaluate(now))
        {
            case StallAction.RefreshStream:
                _log.Warn(
                    $"No progress for {_watchdog.IdleFor(now).TotalMinutes:0} min on {watch.Stream.Channel.Name}: " +
                    "refreshing playback and the realtime connection.");
                _watcher?.Reset();
                _realtime.RequestReconnect();
                break;

            case StallAction.SwitchChannel:
                _log.Warn($"{watch.Stream.Channel.Name} still gives no progress: switching channel.");
                _channelsSetAside[watch.Stream.ChannelId] = now + _options.ChannelSetAside;
                _forceReselect = true;
                _runAgain = true;
                break;

            case StallAction.Escalate:
                _log.Warn(
                    $"Several channels without progress for \"{watch.Campaign.Name}\": setting the campaign aside for " +
                    $"{_options.CampaignSetAside.TotalMinutes:0} min and reloading everything.");
                _channelsSetAside[watch.Stream.ChannelId] = now + _options.ChannelSetAside;
                _campaignsSetAside[watch.Campaign.Id] = now + _options.CampaignSetAside;
                _realtime.RequestReconnect();
                _reloadRequested = true;
                InvalidateWatch();
                break;
        }
    }

    private void SetStatus(EnginePhase phase, StatusReason reason = StatusReason.None, string? channel = null, DateTimeOffset? at = null)
    {
        var status = new EngineStatus(phase, reason, channel, at);
        if (_status == status)
        {
            return;
        }

        _status = status;
        StatusChanged?.Invoke(status);
    }

    private sealed class ClaimAttempt(DateTimeOffset firstSeenAt)
    {
        public DateTimeOffset FirstSeenAt { get; } = firstSeenAt;

        public DateTimeOffset NextAt { get; set; } = firstSeenAt;

        public int Failures { get; set; }
    }
}
