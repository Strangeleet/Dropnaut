using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DropPilot.App.Localization;
using DropPilot.App.Services;
using DropPilot.Core.Engine;
using DropPilot.Core.Infra;
using DropPilot.Core.Model;
using DropPilot.Core.Twitch;

namespace DropPilot.App.ViewModels;

/// <summary>An entry of the queue of campaigns to earn.</summary>
public sealed class QueueItemViewModel(int position, Campaign campaign, DateTimeOffset now, bool isCurrent)
{
    public string Position { get; } = Format.Plain(position);

    public string Name { get; } = campaign.Name;

    public string Game { get; } = campaign.Game.Name;

    public string? ArtUrl { get; } = campaign.Game.BoxArt(96, 128);

    public string Detail { get; } = Loc.T(
        "Home.Queue.Detail",
        Format.Minutes(CampaignRules.RemainingMinutes(campaign, now)),
        Format.EndsIn(campaign.EndsAt, now));

    public bool IsCurrent { get; } = isCurrent;
}

/// <summary>A live channel the user can pick for the campaign being watched.</summary>
public sealed partial class ChannelOptionViewModel(HomeViewModel owner, Campaign campaign, LiveStream stream, bool isCurrent, bool isPinned)
{
    public Campaign Campaign { get; } = campaign;

    public LiveStream Stream { get; } = stream;

    public string Name { get; } = stream.Channel.Name;

    public string Initial { get; } = stream.Channel.Name.Length > 0 ? stream.Channel.Name[..1].ToUpperInvariant() : "?";

    public string Detail { get; } = stream.Viewers > 0
        ? Loc.T("Home.Viewers", Format.Number(stream.Viewers))
        : Loc.T("Home.LiveNow");

    public string? Title { get; } = string.IsNullOrWhiteSpace(stream.Title) ? null : stream.Title.Trim();

    public bool IsCurrent { get; } = isCurrent;

    /// <summary>Text of the tag shown next to the channel being watched.</summary>
    public string Tag { get; } = Loc.T(isCurrent && isPinned ? "Channels.Pinned" : "Channels.Current");

    [RelayCommand]
    private void Pick() => owner.PickChannel(this);
}

/// <summary>Main view: what is being watched now, the queue and a summary.</summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private const int QueueLimit = 6;
    private const int RecentLimit = 6;
    private const int ChannelLimit = 40;

    private readonly AppHost _host;
    private WatchState? _watch;
    private int _channelRequest;

    public HomeViewModel(AppHost host)
    {
        _host = host;
        host.WatchingChanged += OnWatching;
        host.DropUpdated += OnDropUpdated;
        host.PlanChanged += OnPlan;
        host.InventoryChanged += OnInventory;
        host.StatusChanged += OnStatus;
        host.StatsChanged += OnStats;
        OnStatus(host.Status);
        OnInventory(host.Inventory);
        OnPlan(host.Plan);
        OnWatching(host.Watching);
        OnStats();
    }

    public ObservableCollection<QueueItemViewModel> Queue { get; } = [];

    public ObservableCollection<LogEntryViewModel> Recent { get; } = [];

    /// <summary>Live channels of the campaign, filled in when the channel list is opened.</summary>
    public ObservableCollection<ChannelOptionViewModel> Channels { get; } = [];

    [ObservableProperty]
    public partial bool IsWatching { get; set; }

    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string IdleTitle { get; set; } = Loc.T("Home.Idle.Starting.Title");

    [ObservableProperty]
    public partial string IdleDetail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DropName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DropImageUrl { get; set; }

    [ObservableProperty]
    public partial string GameName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CampaignName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CampaignDetail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ChannelName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsChannelPinned { get; set; }

    [ObservableProperty]
    public partial string ViewersText { get; set; } = string.Empty;

    /// <summary>Bar position, 0–100. Between two reports from Twitch it advances as an estimate.</summary>
    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string PercentText { get; set; } = "–";

    [ObservableProperty]
    public partial string MinutesText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RemainingText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EtaText { get; set; } = string.Empty;

    /// <summary>When the progress was last reported and when the next report is due.</summary>
    [ObservableProperty]
    public partial string PulseText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasQueue { get; set; }

    [ObservableProperty]
    public partial string QueueSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ActiveCampaigns { get; set; } = "–";

    [ObservableProperty]
    public partial string LinkedCampaigns { get; set; } = "–";

    [ObservableProperty]
    public partial string ClaimedThisSession { get; set; } = "0";

    [ObservableProperty]
    public partial string MinutesThisSession { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoadingChannels { get; set; }

    /// <summary>Message under the channel list (nothing else live, or the list failed to load).</summary>
    [ObservableProperty]
    public partial string ChannelsNote { get; set; } = string.Empty;

    /// <summary>Short text for the system tray.</summary>
    [ObservableProperty]
    public partial string Summary { get; set; } = Loc.T("Home.Idle.Starting.Title");

    private void OnStatus(EngineStatus status)
    {
        IsPaused = status.Phase == EnginePhase.Paused;
        IsBusy = status.Phase is EnginePhase.Starting or EnginePhase.LoadingInventory or EnginePhase.SelectingChannel or EnginePhase.Recovering;
        if (!IsWatching)
        {
            (IdleTitle, IdleDetail) = Describe(status, DateTimeOffset.UtcNow);
            Summary = IdleTitle;
        }
    }

    private static (string Title, string Detail) Describe(EngineStatus status, DateTimeOffset now)
    {
        // Some states know when they will be looked at again: "…Detail" has an "…DetailAt" twin.
        string Timed(string key) =>
            status.At is { } at && at > now ? Loc.T(key + "At", Format.When(at, now)) : Loc.T(key);

        return status.Phase switch
        {
            EnginePhase.Starting => (Loc.T("Home.Idle.Starting.Title"), Loc.T("Home.Idle.Starting.Detail")),
            EnginePhase.LoadingInventory => (Loc.T("Home.Idle.Loading.Title"), Loc.T("Home.Idle.Loading.Detail")),
            EnginePhase.SelectingChannel => (Loc.T("Home.Idle.Selecting.Title"), Loc.T("Home.Idle.Selecting.Detail")),
            EnginePhase.Paused => (Loc.T("Home.Idle.Paused.Title"), Loc.T("Home.Idle.Paused.Detail")),
            EnginePhase.Recovering => (Loc.T("Home.Idle.Recovering.Title"), Timed("Home.Idle.Recovering.Detail")),
            EnginePhase.Stopped => (
                Loc.T("Home.Idle.Stopped.Title"),
                Loc.T(status.Reason == StatusReason.SessionRejected ? "Home.Idle.SessionRejected.Detail" : "Home.Idle.Stopped.Detail")),
            EnginePhase.Idle => (
                Loc.T("Home.Idle.Nothing.Title"),
                Timed(status.Reason == StatusReason.NoLiveChannels ? "Home.Idle.NoChannels.Detail" : "Home.Idle.NothingToEarn.Detail")),
            _ => (Loc.T("Home.Idle.Selecting.Title"), string.Empty),
        };
    }

    private void OnWatching(WatchState? watch)
    {
        var changedChannel = _watch?.Stream.ChannelId != watch?.Stream.ChannelId;
        _watch = watch;
        if (changedChannel)
        {
            // Whatever list was showing belongs to the previous channel.
            _channelRequest++;
            Channels.Clear();
            IsLoadingChannels = false;
            ChannelsNote = string.Empty;
        }

        Refresh();
        RefreshQueue(_host.Plan);
    }

    private void OnDropUpdated(DropUpdate update)
    {
        if (_watch is { } watch && watch.Campaign.Id == update.Campaign.Id)
        {
            Refresh();
        }
    }

    private void OnStats()
    {
        ClaimedThisSession = Format.Plain(_host.ClaimedThisSession);
        MinutesThisSession = Format.Minutes(_host.MinutesThisSession);
    }

    private void OnInventory(InventorySnapshot? snapshot)
    {
        if (snapshot is null)
        {
            ActiveCampaigns = "–";
            LinkedCampaigns = "–";
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var active = 0;
        var linked = 0;
        foreach (var campaign in snapshot.Campaigns)
        {
            if (!CampaignRules.IsActive(campaign, now))
            {
                continue;
            }

            active++;
            if (campaign.IsLinked)
            {
                linked++;
            }
        }

        ActiveCampaigns = Format.Plain(active);
        LinkedCampaigns = Format.Plain(linked);
        Refresh();
    }

    private void OnPlan(IReadOnlyList<Campaign> plan) => RefreshQueue(plan);

    private void RefreshQueue(IReadOnlyList<Campaign> plan)
    {
        var now = DateTimeOffset.UtcNow;
        Queue.Clear();
        for (var i = 0; i < plan.Count && i < QueueLimit; i++)
        {
            Queue.Add(new QueueItemViewModel(i + 1, plan[i], now, _watch?.Campaign.Id == plan[i].Id));
        }

        HasQueue = Queue.Count > 0;
        QueueSummary = plan.Count == 0 ? Loc.T("Home.Queue.None") : Loc.Count("Home.Queue.Count", plan.Count);
    }

    /// <summary>Recomputes everything shown about the drop in progress. Cheap: called on every report.</summary>
    public void Refresh()
    {
        var now = DateTimeOffset.UtcNow;
        if (_watch is not { } watch)
        {
            if (IsWatching)
            {
                IsWatching = false;
            }

            OnStatus(_host.Status);
            return;
        }

        IsWatching = true;
        var campaign = watch.Campaign;
        var drop = watch.ActiveDrop;
        ChannelName = watch.Stream.Channel.Name;
        IsChannelPinned = watch.IsChannelPinned;
        ViewersText = watch.Stream.Viewers > 0
            ? Loc.T("Home.Viewers", Format.Number(watch.Stream.Viewers))
            : Loc.T("Home.LiveNow");
        GameName = campaign.Game.Name;
        CampaignName = campaign.Name;

        var total = campaign.Drops.Count;
        CampaignDetail = total > 1
            ? $"{Loc.T("Home.CampaignDrops", campaign.ClaimedDrops, total)} · {Format.EndsIn(campaign.EndsAt, now)}"
            : Format.EndsIn(campaign.EndsAt, now);

        if (drop is null)
        {
            DropName = Loc.T("Home.WaitingNextDrop");
            DropImageUrl = campaign.ImageUrl;
            Progress = 0;
            PercentText = "–";
            MinutesText = string.Empty;
            RemainingText = Loc.T("Home.WaitingNextDrop.Detail");
            EtaText = string.Empty;
            PulseText = string.Empty;
            Summary = $"{campaign.Game.Name} · {ChannelName}";
            return;
        }

        DropName = drop.RewardText;
        DropImageUrl = drop.ImageUrl ?? campaign.ImageUrl;
        PercentText = Format.Percent(drop.Progress);
        MinutesText = Loc.T("Home.MinutesOf", drop.CurrentMinutes, drop.RequiredMinutes);
        RemainingText = drop.RemainingMinutes > 0
            ? Loc.T("Home.Remaining", Format.Minutes(drop.RemainingMinutes))
            : Loc.T("Home.Completed");
        EtaText = drop.RemainingMinutes > 0
            ? Loc.T("Home.Eta", Format.Clock(now.AddMinutes(drop.RemainingMinutes)))
            : string.Empty;
        Summary = Loc.T(
            "Tray.Summary.Drop",
            drop.RewardText,
            drop.CurrentMinutes,
            drop.RequiredMinutes,
            Format.Percent(drop.Progress),
            ChannelName);
        Tick(now);
    }

    /// <summary>
    /// Per-second refresh while the view is on screen: how long ago Twitch last reported, the
    /// countdown to the next report and the estimated position of the bar in between.
    /// </summary>
    public void Tick(DateTimeOffset now)
    {
        if (_watch is not { ActiveDrop: { } drop } watch)
        {
            return;
        }

        var last = watch.LastReportAt is { } reportedAt
            ? SourceName(watch.LastReportSource) is { } source
                ? Loc.T("Home.Pulse.LastFrom", Format.Ago(reportedAt, now), source)
                : Loc.T("Home.Pulse.Last", Format.Ago(reportedAt, now))
            : Loc.T("Home.Pulse.Waiting");
        if (IsPaused || drop.RemainingMinutes <= 0)
        {
            PulseText = last;
        }
        else
        {
            var next = watch.NextReportAt > now
                ? Loc.T("Home.Pulse.Next", Format.Countdown(watch.NextReportAt - now))
                : Loc.T("Home.Pulse.Due");
            PulseText = $"{last} · {next}";
        }

        Progress = EstimatedProgress(watch, drop, now) * 100;
    }

    /// <summary>
    /// Twitch counts whole minutes. To show that time is passing, the bar adds the part of the
    /// minute under way, but never a whole one, and only while reports keep arriving.
    /// </summary>
    private double EstimatedProgress(WatchState watch, Drop drop, DateTimeOffset now)
    {
        if (drop.RequiredMinutes <= 0 || drop.RemainingMinutes <= 0 || IsPaused)
        {
            return drop.Progress;
        }

        var since = now - (watch.LastMinuteAt ?? watch.StartedAt);
        var fraction = since > TimeSpan.FromMinutes(2) ? 0 : Math.Clamp(since.TotalMinutes, 0, 0.9);
        return Math.Clamp((drop.CurrentMinutes + fraction) / drop.RequiredMinutes, 0, 1);
    }

    private static string? SourceName(ProgressSource source) => source switch
    {
        ProgressSource.Realtime => Loc.T("Home.Pulse.Source.Realtime"),
        ProgressSource.Poll => Loc.T("Home.Pulse.Source.Poll"),
        ProgressSource.Inventory => Loc.T("Home.Pulse.Source.Inventory"),
        _ => null,
    };

    public void AddRecent(LogEntry entry)
    {
        if (entry.Level < LogLevel.Info)
        {
            return;
        }

        Recent.Insert(0, new LogEntryViewModel(entry));
        while (Recent.Count > RecentLimit)
        {
            Recent.RemoveAt(Recent.Count - 1);
        }
    }

    /// <summary>Fills the channel list. Asked of Twitch only when the user opens it.</summary>
    [RelayCommand]
    private async Task LoadChannelsAsync()
    {
        if (_watch is not { } watch)
        {
            return;
        }

        var request = ++_channelRequest;
        Channels.Clear();
        ChannelsNote = string.Empty;
        IsLoadingChannels = true;
        try
        {
            var streams = await _host.ListChannelsAsync(watch.Campaign);
            if (request != _channelRequest || _watch is not { } current)
            {
                return;
            }

            // The channel being watched always heads the list, even if Twitch left it out.
            var ordered = streams
                .Where(stream => stream.ChannelId != current.Stream.ChannelId)
                .Take(ChannelLimit)
                .Prepend(streams.FirstOrDefault(stream => stream.ChannelId == current.Stream.ChannelId) ?? current.Stream);
            foreach (var stream in ordered)
            {
                var isCurrent = stream.ChannelId == current.Stream.ChannelId;
                Channels.Add(new ChannelOptionViewModel(this, current.Campaign, stream, isCurrent, current.IsChannelPinned));
            }

            ChannelsNote = Channels.Count <= 1 ? Loc.T("Channels.Empty") : string.Empty;
        }
        catch (Exception exception) when (exception is TwitchUnavailableException or TwitchAuthException or GqlException or OperationCanceledException)
        {
            if (request == _channelRequest)
            {
                ChannelsNote = Loc.T("Channels.Failed");
            }
        }
        finally
        {
            if (request == _channelRequest)
            {
                IsLoadingChannels = false;
            }
        }
    }

    internal void PickChannel(ChannelOptionViewModel option)
    {
        if (!option.IsCurrent)
        {
            _host.WatchChannel(option.Campaign, option.Stream);
        }
    }

    /// <summary>Drops the user's pick: leaves this channel and lets the app choose again.</summary>
    [RelayCommand]
    private void ChooseAutomatically() => _host.Send(EngineCommand.SwitchChannel);

    [RelayCommand]
    private void TogglePause() => _host.TogglePause();

    [RelayCommand]
    private void Reload() => _host.Send(EngineCommand.Reload);

    [RelayCommand]
    private void OpenChannel()
    {
        if (_watch is { } watch)
        {
            _host.OpenUrl("https://www.twitch.tv/" + Uri.EscapeDataString(watch.Stream.Channel.Login));
        }
    }

    public void Dispose()
    {
        _channelRequest++;
        _host.WatchingChanged -= OnWatching;
        _host.DropUpdated -= OnDropUpdated;
        _host.PlanChanged -= OnPlan;
        _host.InventoryChanged -= OnInventory;
        _host.StatusChanged -= OnStatus;
        _host.StatsChanged -= OnStats;
    }
}
