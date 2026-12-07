using System.Collections.Concurrent;
using System.Diagnostics;
using Dropnaut.Core.Config;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Engine;
using Dropnaut.Core.Model;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

/// <summary>
/// Tests of the whole engine with fakes for the API, the realtime feed and the player.
/// They use millisecond intervals so each scenario lasts a fraction of a second.
/// </summary>
public sealed class WatchEngineTests
{
    private const string UserId = "100000001";

    // ───────────── Test doubles ─────────────

    /// <summary>Clock that starts at the fixed instant of the tests and advances in real time.</summary>
    private sealed class ShiftedClock : TimeProvider
    {
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();

        public override DateTimeOffset GetUtcNow() => Make.Now + _elapsed.Elapsed;
    }

    private sealed class FakeApi : ITwitchApi
    {
        private readonly Lock _gate = new();
        private List<Campaign> _campaigns = [];
        private readonly Dictionary<string, List<LiveStream>> _directory = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _offered = new(StringComparer.Ordinal);

        public ConcurrentQueue<string> Claims { get; } = new();

        public Func<string, ClaimResult> ClaimBehavior { get; set; } = static _ => ClaimResult.Claimed;

        public Func<Exception?>? CampaignsFailure { get; set; }

        public DropSession? CurrentDrop { get; set; }

        public int CampaignLoads { get; private set; }

        public int DirectoryQueries { get; private set; }

        public void SetCampaigns(params Campaign[] campaigns)
        {
            lock (_gate)
            {
                _campaigns = [.. campaigns];
            }
        }

        public void SetStreams(string game, params LiveStream[] streams)
        {
            lock (_gate)
            {
                _directory["game-" + game.ToLowerInvariant()] = [.. streams];
            }
        }

        public void SetOffered(string channelId, params string[] campaignIds)
        {
            lock (_gate)
            {
                _offered[channelId] = [.. campaignIds];
            }
        }

        public Task<IReadOnlyList<Campaign>> GetCampaignsAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                CampaignLoads++;
                if (CampaignsFailure?.Invoke() is { } failure)
                {
                    throw failure;
                }

                return Task.FromResult<IReadOnlyList<Campaign>>([.. _campaigns]);
            }
        }

        public Task<IReadOnlyList<LiveStream>> GetDropsStreamsAsync(Game game, int limit, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                DirectoryQueries++;
                return Task.FromResult<IReadOnlyList<LiveStream>>(
                    _directory.TryGetValue(game.Id, out var streams) ? [.. streams] : []);
            }
        }

        public Task<IReadOnlyList<LiveStream>> GetLiveStreamsAsync(IReadOnlyList<ChannelRef> channels, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                var ids = channels.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
                return Task.FromResult<IReadOnlyList<LiveStream>>(
                    [.. _directory.Values.SelectMany(s => s).Where(s => ids.Contains(s.ChannelId))]);
            }
        }

        public Task<IReadOnlySet<string>?> GetAvailableCampaignIdsAsync(string channelId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                return Task.FromResult<IReadOnlySet<string>?>(_offered.TryGetValue(channelId, out var ids) ? ids : null);
            }
        }

        public Task<PlaybackToken?> GetPlaybackTokenAsync(string channelLogin, CancellationToken cancellationToken) =>
            Task.FromResult<PlaybackToken?>(new PlaybackToken("valor", "firma"));

        public Task<DropSession?> GetCurrentDropAsync(string channelId, CancellationToken cancellationToken) =>
            Task.FromResult(CurrentDrop);

        public Task<ClaimResult> ClaimDropAsync(string dropInstanceId, CancellationToken cancellationToken)
        {
            Claims.Enqueue(dropInstanceId);
            return Task.FromResult(ClaimBehavior(dropInstanceId));
        }

        public Task<Game?> FindGameAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult<Game?>(null);

        public Task<TwitchHistory> GetHistoryAsync(IReadOnlySet<string> knownCampaignIds, CancellationToken cancellationToken) =>
            Task.FromResult(TwitchHistory.Empty);
    }

    private sealed class FakeFeed : IRealtimeFeed
    {
        private volatile string[] _topics = [];

        public event Action<PubSubEvent>? EventReceived;

        public event Action<bool>? ConnectionChanged;

        public event Action? AuthorizationRejected;

        public bool IsConnected => true;

        public int Reconnects { get; private set; }

        public string[] Topics => _topics;

        public void SetTopics(IEnumerable<string> topics) => _topics = [.. topics];

        public void RequestReconnect() => Reconnects++;

        public void Raise(PubSubEvent realtimeEvent) => EventReceived?.Invoke(realtimeEvent);

        public void RejectAuthorization() => AuthorizationRejected?.Invoke();

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            ConnectionChanged?.Invoke(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private sealed class FakeWatcher(Harness owner) : IStreamWatcher
    {
        public Task<WatchResult> WatchOnceAsync(string channelLogin, CancellationToken cancellationToken)
        {
            owner.WatchCalls.AddOrUpdate(channelLogin, 1, static (_, n) => n + 1);
            return Task.FromResult(owner.WatchBehavior(channelLogin));
        }

        public void Reset() => Interlocked.Increment(ref owner.WatcherResets);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private Task? _run;

#pragma warning disable CA1051 // Public field: incremented with Interlocked from the player fake.
        public int WatcherResets;
#pragma warning restore CA1051

        public FakeApi Api { get; } = new();

        public FakeFeed Feed { get; } = new();

        public ActivityLog Log { get; } = new() { MinimumMemoryLevel = LogLevel.Debug };

        public ConcurrentDictionary<string, int> WatchCalls { get; } = new(StringComparer.Ordinal);

        public Func<string, WatchResult> WatchBehavior { get; set; } = static _ => new WatchResult(WatchStatus.Ok, 3);

        public ConcurrentQueue<WatchState?> Watching { get; } = new();

        public ConcurrentQueue<EngineStatus> Statuses { get; } = new();

        public ConcurrentQueue<DropUpdate> Claimed { get; } = new();

        public ConcurrentQueue<DropUpdate> Updates { get; } = new();

        public int SessionRejections { get; private set; }

        public WatchEngine? Engine { get; private set; }

        public WatchState? Current { get; private set; }

        public static EngineOptions FastOptions(StallOptions? stall = null) => new()
        {
            WatchInterval = TimeSpan.FromMilliseconds(25),
            Tick = TimeSpan.FromMilliseconds(25),
            IdleTick = TimeSpan.FromMilliseconds(40),
            InventoryReload = TimeSpan.FromMinutes(30),
            BetterTargetProbe = TimeSpan.FromMilliseconds(120),
            IdleSearch = TimeSpan.FromMilliseconds(120),
            ProgressPollAfter = TimeSpan.FromHours(1),
            ProgressPollEvery = TimeSpan.FromHours(1),
            DirectoryCacheLifetime = TimeSpan.FromMilliseconds(20),
            ClaimGrace = TimeSpan.FromMilliseconds(120),
            PostClaimReload = TimeSpan.FromMinutes(30),
            WatchFailuresBeforeSwitch = 3,
            VerifyAfterBroadcastChange = TimeSpan.FromMilliseconds(50),
            RecoveryInitial = TimeSpan.FromMilliseconds(40),
            RecoveryMaximum = TimeSpan.FromMilliseconds(80),
            Stall = stall ?? new StallOptions { RefreshAfter = TimeSpan.FromHours(1), SwitchAfter = TimeSpan.FromHours(2) },
        };

        public void Start(WatchPreferences preferences, EngineOptions? options = null)
        {
            var engine = new WatchEngine(Api, Feed, () => new FakeWatcher(this), UserId, preferences, Log, options ?? FastOptions(), new ShiftedClock());
            engine.WatchingChanged += state =>
            {
                Current = state;
                Watching.Enqueue(state);
            };
            engine.StatusChanged += Statuses.Enqueue;
            engine.DropClaimed += Claimed.Enqueue;
            engine.DropUpdated += Updates.Enqueue;
            engine.SessionRejected += () => SessionRejections++;
            Engine = engine;
            _run = Task.Run(() => engine.RunAsync(_cancellation.Token));
        }

        public Task Completion => _run ?? Task.CompletedTask;

        public async Task Until(Func<bool> condition, string what, int timeoutMs = 5000)
        {
            var deadline = Stopwatch.StartNew();
            while (!condition())
            {
                if (deadline.ElapsedMilliseconds > timeoutMs)
                {
                    var log = string.Join(Environment.NewLine, Log.Snapshot().Select(ActivityLog.FormatLine));
                    Assert.Fail($"Did not happen in time: {what}. Watching: {Current?.Stream.ChannelId ?? "nothing"} / {Current?.Campaign.Id}.{Environment.NewLine}{log}");
                }

                await Task.Delay(5);
            }
        }

        public Task UntilWatching(string channelId, string? campaignId = null) => Until(
            () => Current is { } w && w.Stream.ChannelId == channelId && (campaignId is null || w.Campaign.Id == campaignId),
            $"watch channel {channelId}" + (campaignId is null ? string.Empty : $" for {campaignId}"));

        public async ValueTask DisposeAsync()
        {
            await _cancellation.CancelAsync();
            if (_run is not null)
            {
                await _run.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            _cancellation.Dispose();
            await Log.DisposeAsync();
        }
    }

    private static WatchPreferences Prefs(params string[] priority) =>
        Make.Preferences(priority, mode: PriorityMode.PriorityOnly, verify: true);

    // ───────────── Scenarios ─────────────

    [Fact]
    public async Task Watches_the_biggest_channel_of_the_top_priority_campaign()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("pal", "Palworld"), Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 50), Make.Stream("2", "Fortnite", 900));
        h.Api.SetStreams("Palworld", Make.Stream("7", "Palworld", 5000));
        h.Start(Prefs("Fortnite", "Palworld"));

        await h.UntilWatching("2", "fort");
        await h.Until(() => h.WatchCalls.GetValueOrDefault("login2") >= 2, "the player runs cycles");

        Assert.Equal("d-fort", h.Current!.ActiveDrop!.Id);
        Assert.Contains(PubSubTopics.StreamState("2"), h.Feed.Topics);
        Assert.Contains(PubSubTopics.StreamUpdate("2"), h.Feed.Topics);
        Assert.Contains(PubSubTopics.UserDrops(UserId), h.Feed.Topics);
        Assert.Contains(h.Statuses, s => s.Phase == EnginePhase.Watching);
        Assert.False(h.WatchCalls.ContainsKey("login7"));
    }

    [Fact]
    public async Task Stays_idle_when_nothing_can_be_earned()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("otro", "Juego Sin Prioridad"), Make.Campaign("sin", "Fortnite", linked: false));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));

        await h.Until(() => h.Statuses.Any(s => s.Phase == EnginePhase.Idle), "go idle");
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Null(h.Current);
        Assert.Empty(h.WatchCalls);
        Assert.Equal(StatusReason.NothingToEarn, h.Engine!.Status.Reason);
    }

    [Fact]
    public async Task Idle_status_says_when_the_next_channel_search_is_due()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Start(Prefs("Fortnite"));

        await h.Until(() => h.Engine!.Status is { Phase: EnginePhase.Idle, Reason: StatusReason.NoLiveChannels }, "go idle for lack of channels");

        Assert.NotNull(h.Engine!.Status.At);
        Assert.Null(h.Current);
    }

    [Fact]
    public async Task Moves_to_another_channel_when_the_stream_goes_offline()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        h.Feed.Raise(new StreamDownEvent("1"));

        await h.UntilWatching("2", "fort");
        Assert.DoesNotContain(PubSubTopics.StreamState("1"), h.Feed.Topics);
        Assert.Contains(PubSubTopics.StreamState("2"), h.Feed.Topics);
    }

    [Fact]
    public async Task Moves_on_when_playback_reports_the_channel_offline_or_keeps_failing()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 500), Make.Stream("3", "Fortnite", 50));
        h.WatchBehavior = login => login switch
        {
            "login1" => new WatchResult(WatchStatus.Offline),
            "login2" => new WatchResult(WatchStatus.Failed, Detail: "HTTP 500"),
            _ => new WatchResult(WatchStatus.Ok, 2),
        };
        h.Start(Prefs("Fortnite"));

        await h.UntilWatching("3");
        Assert.Equal(1, h.WatchCalls["login1"]);
        Assert.True(h.WatchCalls["login2"] >= 3);
    }

    [Fact]
    public async Task Falls_back_to_the_next_campaign_and_returns_when_the_preferred_one_is_live()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"), Make.Campaign("pal", "Palworld"));
        h.Api.SetStreams("Palworld", Make.Stream("7", "Palworld"));
        h.Start(Prefs("Fortnite", "Palworld"));
        await h.UntilWatching("7", "pal");

        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));

        await h.UntilWatching("1", "fort");
    }

    [Fact]
    public async Task Never_leaves_a_working_channel_for_a_bigger_one_of_the_same_campaign()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"), Make.Campaign("pal", "Palworld"));
        h.Api.SetStreams("Fortnite", Make.Stream("2", "Fortnite", 50));
        h.Api.SetStreams("Palworld", Make.Stream("7", "Palworld", 9000));
        h.Start(Prefs("Fortnite", "Palworld"));
        await h.UntilWatching("2", "fort");
        var queries = h.Api.DirectoryQueries;

        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 99000), Make.Stream("2", "Fortnite", 50));
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.Equal("2", h.Current!.Stream.ChannelId);
        Assert.All(h.Watching, w => Assert.True(w is null || w.Stream.ChannelId == "2"));
        // While the top-priority campaign is being watched there is nothing better to look for.
        Assert.Equal(queries, h.Api.DirectoryQueries);
    }

    [Fact]
    public async Task Skips_channels_that_do_not_offer_the_campaign()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Api.SetOffered("1", "another-campaign");
        h.Api.SetOffered("2", "fort");
        h.Start(Prefs("Fortnite"));

        await h.UntilWatching("2");
        Assert.False(h.WatchCalls.ContainsKey("login1"));
    }

    [Fact]
    public async Task Restricted_campaign_only_uses_its_allowed_channels()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite", allowed: [Make.Channel("2")]));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Start(Prefs("Fortnite"));

        await h.UntilWatching("2");
    }

    [Fact]
    public async Task Realtime_progress_updates_the_drop_and_claims_it_when_complete()
    {
        await using var h = new Harness();
        var campaign = Make.Campaign("fort", "Fortnite", drops:
        [
            Make.Drop("d1", 60, current: 58, campaignId: "fort"),
            Make.Drop("d2", 120, current: 58, campaignId: "fort"),
        ]);
        h.Api.SetCampaigns(campaign);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");
        Assert.Equal("d1", h.Current!.ActiveDrop!.Id);

        h.Feed.Raise(new DropProgressEvent("d1", 59, 60));
        await h.Until(() => campaign.Drops[0].CurrentMinutes == 59, "show minute 59");
        // The sibling drop shares the clock and advances by inference.
        await h.Until(() => campaign.Drops[1].CurrentMinutes == 59, "infer the progress of the sibling drop");
        await h.Until(() => h.Current?.LastMinuteAt is not null, "record when the last minute was counted");
        Assert.Empty(h.Api.Claims);

        h.Feed.Raise(new DropProgressEvent("d1", 60, 60));
        h.Feed.Raise(new DropClaimReadyEvent("d1", "instancia-real"));

        await h.Until(() => !h.Claimed.IsEmpty, "claim the drop");
        Assert.Equal(["instancia-real"], h.Api.Claims);
        Assert.True(campaign.Drops[0].IsClaimed);
        Assert.Equal("d1", h.Claimed.First().Drop.Id);
        // It stays on the same channel with the next drop of the campaign.
        await h.Until(() => h.Current?.ActiveDrop?.Id == "d2", "move on to the next drop");
        Assert.Equal("1", h.Current!.Stream.ChannelId);
    }

    [Fact]
    public async Task Claims_with_a_built_id_when_twitch_never_sends_one()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite", drops: [Make.Drop("d1", 60, current: 59, campaignId: "fort")]));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        h.Feed.Raise(new DropProgressEvent("d1", 60, 60));

        await h.Until(() => !h.Claimed.IsEmpty, "claim with a built id");
        Assert.Equal([$"{UserId}#fort#d1"], h.Api.Claims);
        // With nothing else to earn, it stops watching the channel.
        await h.Until(() => h.Current is null, "stop watching");
    }

    [Fact]
    public async Task Claims_drops_that_were_already_complete_at_startup()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite", drops: [Make.Drop("d1", 60, current: 60, campaignId: "fort", claimId: "pendiente")]));
        h.Start(Prefs("Fortnite"));

        await h.Until(() => !h.Claimed.IsEmpty, "claim at startup");
        Assert.Equal(["pendiente"], h.Api.Claims);
    }

    [Fact]
    public async Task A_failed_claim_is_retried_later_without_hammering()
    {
        await using var h = new Harness();
        h.Api.ClaimBehavior = static _ => ClaimResult.Failed;
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite", drops: [Make.Drop("d1", 60, current: 60, campaignId: "fort", claimId: "x")]));
        h.Start(Prefs("Fortnite"));

        await h.Until(() => !h.Api.Claims.IsEmpty, "attempt the claim");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Single(h.Api.Claims);
        Assert.Empty(h.Claimed);
    }

    [Fact]
    public async Task Progress_of_another_game_does_not_change_what_is_being_watched()
    {
        await using var h = new Harness();
        var other = Make.Campaign("pal", "Palworld", drops: [Make.Drop("p1", 60, current: 10, campaignId: "pal")]);
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"), other);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite", "Palworld"));
        await h.UntilWatching("1", "fort");

        // For example, another session of the same account watching Palworld.
        h.Feed.Raise(new DropProgressEvent("p1", 11, 60));

        await h.Until(() => other.Drops[0].CurrentMinutes == 11, "show the progress of the other game");
        Assert.Equal("fort", h.Current!.Campaign.Id);
        Assert.Null(h.Current.LastMinuteAt);
    }

    [Fact]
    public async Task Follows_the_campaign_twitch_is_actually_counting_on_the_channel()
    {
        await using var h = new Harness();
        var second = Make.Campaign("fort-b", "Fortnite", ends: Make.Now.AddDays(9), drops: [Make.Drop("b1", 60, campaignId: "fort-b")]);
        h.Api.SetCampaigns(Make.Campaign("fort-a", "Fortnite", ends: Make.Now.AddDays(2)), second);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1", "fort-a");

        h.Feed.Raise(new DropProgressEvent("b1", 1, 60));

        await h.UntilWatching("1", "fort-b");
        Assert.Equal("b1", h.Current!.ActiveDrop!.Id);
    }

    [Fact]
    public async Task Changes_channel_when_the_streamer_switches_game()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        // The directory still lists the channel (it is slow to update): it must not be picked again.
        h.Feed.Raise(new BroadcastChangedEvent("1", "game-fortnite", "game-otro", "Otro"));

        await h.UntilWatching("2");
        Assert.Equal("2", h.Watching.Last()!.Stream.ChannelId);
    }

    [Fact]
    public async Task Leaves_a_channel_that_turned_drops_off()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Api.SetOffered("1", "fort");
        h.Api.SetOffered("2", "fort");
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        // The title changes (same game) and the channel stops offering the campaign.
        h.Api.SetOffered("1");
        h.Feed.Raise(new BroadcastChangedEvent("1", "game-fortnite", "game-fortnite", "Fortnite"));

        await h.UntilWatching("2");
    }

    [Fact]
    public async Task Watchdog_refreshes_then_switches_channel_when_progress_stalls()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        var stall = new StallOptions { RefreshAfter = TimeSpan.FromMilliseconds(150), SwitchAfter = TimeSpan.FromMilliseconds(350), MaxStalledChannels = 5 };
        h.Start(Prefs("Fortnite"), Harness.FastOptions(stall));
        await h.UntilWatching("1");

        await h.Until(() => h.WatcherResets >= 1 && h.Feed.Reconnects >= 1, "refresh playback and realtime");
        Assert.Equal("1", h.Current!.Stream.ChannelId);

        await h.UntilWatching("2");
        Assert.Contains(h.Log.Snapshot(), e => e.Level == LogLevel.Warning && e.Message.Contains("still gives no progress", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Watchdog_stays_quiet_while_minutes_keep_coming()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite", drops: [Make.Drop("d1", 600, campaignId: "fort")]));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        var stall = new StallOptions { RefreshAfter = TimeSpan.FromMilliseconds(200), SwitchAfter = TimeSpan.FromMilliseconds(400), MaxStalledChannels = 5 };
        h.Start(Prefs("Fortnite"), Harness.FastOptions(stall));
        await h.UntilWatching("1");

        for (var minute = 1; minute <= 12; minute++)
        {
            h.Feed.Raise(new DropProgressEvent("d1", minute, 600));
            await Task.Delay(60, TestContext.Current.CancellationToken);
        }

        Assert.Equal("1", h.Current!.Stream.ChannelId);
        Assert.Equal(0, h.WatcherResets);
        Assert.Equal(0, h.Feed.Reconnects);
    }

    [Fact]
    public async Task Watchdog_sets_the_campaign_aside_after_several_stalled_channels()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"), Make.Campaign("pal", "Palworld"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Api.SetStreams("Palworld", Make.Stream("7", "Palworld"));
        var stall = new StallOptions { RefreshAfter = TimeSpan.FromMilliseconds(80), SwitchAfter = TimeSpan.FromMilliseconds(160), MaxStalledChannels = 2 };
        h.Start(Prefs("Fortnite", "Palworld"), Harness.FastOptions(stall));

        await h.UntilWatching("1", "fort");
        await h.UntilWatching("2", "fort");
        // Two channels without progress: the campaign goes to the end of the queue and the inventory is reloaded.
        await h.UntilWatching("7", "pal");
        Assert.True(h.Api.CampaignLoads >= 2);
    }

    [Fact]
    public async Task Falls_back_to_polling_when_realtime_progress_does_not_arrive()
    {
        await using var h = new Harness();
        var campaign = Make.Campaign("fort", "Fortnite", drops: [Make.Drop("d1", 60, current: 5, campaignId: "fort")]);
        h.Api.SetCampaigns(campaign);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Api.CurrentDrop = new DropSession("d1", 9, 60, "1", "Channel1");
        var options = Harness.FastOptions() with { ProgressPollAfter = TimeSpan.FromMilliseconds(80), ProgressPollEvery = TimeSpan.FromMilliseconds(60) };
        h.Start(Prefs("Fortnite"), options);
        await h.UntilWatching("1");

        await h.Until(() => campaign.Drops[0].CurrentMinutes == 9, "read the progress with a query");
        await h.Until(() => h.Current is { LastReportSource: ProgressSource.Poll }, "record where the report came from");
        Assert.NotNull(h.Current!.LastMinuteAt);
        Assert.NotNull(h.Current.LastReportAt);
    }

    [Fact]
    public async Task Tells_when_the_next_progress_report_is_due()
    {
        await using var h = new Harness();
        var campaign = Make.Campaign("fort", "Fortnite", drops: [Make.Drop("d1", 60, current: 5, campaignId: "fort")]);
        h.Api.SetCampaigns(campaign);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        var options = Harness.FastOptions() with
        {
            ProgressCadence = TimeSpan.FromMinutes(1),
            ProgressPollAfter = TimeSpan.FromMinutes(10),
            ProgressPollEvery = TimeSpan.FromMinutes(10),
        };
        h.Start(Prefs("Fortnite"), options);
        await h.UntilWatching("1");

        // Nothing reported yet: the first news would be the fallback query.
        var started = h.Current!;
        Assert.Null(started.LastReportAt);
        Assert.Equal(started.StartedAt + TimeSpan.FromMinutes(10), started.NextReportAt);

        h.Feed.Raise(new DropProgressEvent("d1", 6, 60));

        await h.Until(() => h.Current is { LastReportSource: ProgressSource.Realtime }, "record the realtime report");
        // Realtime is flowing: the next report is expected one cadence later.
        var reported = h.Current!;
        Assert.Equal(reported.LastReportAt + TimeSpan.FromMinutes(1), reported.NextReportAt);
    }

    [Fact]
    public async Task Recovers_by_itself_after_twitch_failures()
    {
        await using var h = new Harness();
        var failures = 3;
        h.Api.CampaignsFailure = () => failures-- > 0 ? new TwitchUnavailableException("Twitch is not responding") : null;
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));

        await h.UntilWatching("1");
        Assert.Contains(h.Statuses, s => s.Phase == EnginePhase.Recovering);
        Assert.Equal(0, h.SessionRejections);
    }

    [Fact]
    public async Task Survives_unexpected_exceptions()
    {
        await using var h = new Harness();
        var failures = 2;
        h.Api.CampaignsFailure = () => failures-- > 0 ? new InvalidOperationException("unexpected failure") : null;
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));

        await h.UntilWatching("1");
    }

    [Fact]
    public async Task Stops_and_reports_when_the_session_is_rejected()
    {
        await using var h = new Harness();
        h.Api.CampaignsFailure = static () => new TwitchAuthException("invalid token");
        h.Start(Prefs("Fortnite"));

        await h.Until(() => h.SessionRejections == 1, "report the rejected session");
        await h.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(EnginePhase.Stopped, h.Engine!.Status.Phase);
    }

    [Fact]
    public async Task Pause_stops_watching_and_resume_picks_up_again()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        h.Engine!.Send(EngineCommand.Pause);
        await h.Until(() => h.Current is null && h.Engine.Status.Phase == EnginePhase.Paused, "pause");
        var calls = h.WatchCalls["login1"];
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.InRange(h.WatchCalls["login1"], calls, calls + 1);

        h.Engine.Send(EngineCommand.Resume);
        await h.UntilWatching("1");
    }

    [Fact]
    public async Task Manual_channel_switch_picks_a_different_channel()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 50));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        h.Engine!.Send(EngineCommand.SwitchChannel);

        await h.UntilWatching("2");
    }

    [Fact]
    public async Task Manual_switch_keeps_the_channel_when_there_is_no_alternative()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        h.Engine!.Send(EngineCommand.SwitchChannel);
        await Task.Delay(250, TestContext.Current.CancellationToken);

        Assert.Equal("1", h.Current!.Stream.ChannelId);
    }

    [Fact]
    public async Task Watches_the_channel_the_user_picked_until_it_goes_offline()
    {
        await using var h = new Harness();
        var campaign = Make.Campaign("fort", "Fortnite");
        var small = Make.Stream("2", "Fortnite", 50);
        h.Api.SetCampaigns(campaign);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), small);
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");
        Assert.False(h.Current!.IsChannelPinned);

        h.Engine!.WatchChannel(campaign, small);

        await h.UntilWatching("2", "fort");
        Assert.True(h.Current!.IsChannelPinned);
        // The picked channel is kept even though a bigger one is live.
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal("2", h.Current!.Stream.ChannelId);

        h.Feed.Raise(new StreamDownEvent("2"));

        // Once it goes offline the engine goes back to choosing by itself.
        await h.UntilWatching("1", "fort");
        Assert.False(h.Current!.IsChannelPinned);
    }

    [Fact]
    public async Task Ignores_a_picked_channel_that_cannot_earn_the_campaign()
    {
        await using var h = new Harness();
        var campaign = Make.Campaign("fort", "Fortnite");
        h.Api.SetCampaigns(campaign);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        h.Engine!.WatchChannel(campaign, Make.Stream("9", "Palworld"));

        await h.Until(
            () => h.Log.Snapshot().Any(e => e.Message.Contains("cannot be used", StringComparison.Ordinal)),
            "reject the channel");
        Assert.Equal("1", h.Current!.Stream.ChannelId);
        Assert.False(h.Current.IsChannelPinned);
    }

    [Fact]
    public async Task Automatic_switch_forgets_the_channel_the_user_picked()
    {
        await using var h = new Harness();
        var campaign = Make.Campaign("fort", "Fortnite");
        var small = Make.Stream("2", "Fortnite", 50);
        h.Api.SetCampaigns(campaign);
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite", 900), small);
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");
        h.Engine!.WatchChannel(campaign, small);
        await h.UntilWatching("2");

        h.Engine.Send(EngineCommand.SwitchChannel);

        await h.UntilWatching("1");
        Assert.False(h.Current!.IsChannelPinned);
    }

    [Fact]
    public async Task New_preferences_replan_and_retarget()
    {
        await using var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"), Make.Campaign("pal", "Palworld"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Api.SetStreams("Palworld", Make.Stream("7", "Palworld"));
        h.Start(Prefs("Fortnite", "Palworld"));
        await h.UntilWatching("1", "fort");

        h.Engine!.UpdatePreferences(Prefs("Palworld", "Fortnite"));
        await h.UntilWatching("7", "pal");

        h.Engine.UpdatePreferences(Make.Preferences(["Palworld", "Fortnite"], exclude: ["Palworld"], mode: PriorityMode.PriorityOnly));
        await h.UntilWatching("1", "fort");
    }

    [Fact]
    public async Task Stops_cleanly_on_cancellation()
    {
        var h = new Harness();
        h.Api.SetCampaigns(Make.Campaign("fort", "Fortnite"));
        h.Api.SetStreams("Fortnite", Make.Stream("1", "Fortnite"));
        h.Start(Prefs("Fortnite"));
        await h.UntilWatching("1");

        await h.DisposeAsync();

        Assert.True(h.Completion.IsCompletedSuccessfully);
        Assert.Equal(EnginePhase.Stopped, h.Engine!.Status.Phase);
        var calls = h.WatchCalls["login1"];
        await Task.Delay(120, TestContext.Current.CancellationToken);
        Assert.Equal(calls, h.WatchCalls["login1"]);
    }
}
