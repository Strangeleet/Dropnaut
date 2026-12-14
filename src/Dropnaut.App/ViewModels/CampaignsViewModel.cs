using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.Core.Engine;
using Dropnaut.Core.Model;

namespace Dropnaut.App.ViewModels;

public enum CampaignFilter
{
    All,
    Queue,
    Linked,
    Unlinked,
    Upcoming,
}

public sealed partial class FilterOption(CampaignFilter filter, string label) : ObservableObject
{
    public CampaignFilter Filter { get; } = filter;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial int Count { get; set; }
}

/// <summary>A drop inside a campaign card.</summary>
public sealed partial class DropItemViewModel : ObservableObject
{
    private readonly Drop _drop;

    public DropItemViewModel(Drop drop)
    {
        _drop = drop;
        Name = drop.RewardText;
        ImageUrl = drop.ImageUrl;
        Refresh(isActive: false);
    }

    public string Id => _drop.Id;

    public string Name { get; }

    public string? ImageUrl { get; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsClaimed { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    public void Refresh(bool isActive)
    {
        IsClaimed = _drop.IsClaimed;
        IsActive = isActive && !_drop.IsClaimed;
        Progress = _drop.IsClaimed ? 100 : _drop.Progress * 100;
        Text = _drop switch
        {
            { IsClaimed: true } => Loc.T("Drop.Claimed"),
            { RequiredMinutes: <= 0 } => Loc.T("Drop.NoWatchTime"),
            { IsWatchComplete: true } => Loc.T("Drop.Ready"),
            _ => Loc.T("Drop.Minutes", _drop.CurrentMinutes, _drop.RequiredMinutes),
        };
    }
}

/// <summary>Card of a campaign with its drops.</summary>
public sealed partial class CampaignItemViewModel : ObservableObject
{
    private readonly CampaignsViewModel _owner;

    public CampaignItemViewModel(CampaignsViewModel owner, Campaign campaign)
    {
        _owner = owner;
        Campaign = campaign;
        Drops = [.. campaign.Drops.Select(static d => new DropItemViewModel(d))];
    }

    public Campaign Campaign { get; private set; }

    public string Id => Campaign.Id;

    public string Name => Campaign.Name;

    public string GameName => Campaign.Game.Name;

    public string? ArtUrl => Campaign.Game.BoxArt(120, 160);

    public bool IsLinked => Campaign.IsLinked;

    /// <summary>Badges or emotes with no page to link an account on: there is nothing to link.</summary>
    public bool NeedsNoLink => Campaign.NeedsNoLink;

    /// <summary>The game account could be linked and is not.</summary>
    public bool IsUnlinked => !Campaign.IsLinked && !Campaign.NeedsNoLink;

    public bool CanLink => !Campaign.IsLinked && !string.IsNullOrEmpty(Campaign.LinkUrl);

    public bool HasDetails => !string.IsNullOrEmpty(Campaign.DetailsUrl);

    public bool IsRestricted => Campaign.IsRestricted;

    public string ChannelsText => Campaign.AllowedChannels.Count switch
    {
        0 => Loc.T("Campaigns.Channels.Any"),
        1 => Loc.T("Campaigns.Channels.One", Campaign.AllowedChannels[0].Name),
        var count => Loc.T("Campaigns.Channels.Many", count),
    };

    public ObservableCollection<DropItemViewModel> Drops { get; private set; }

    [ObservableProperty]
    public partial string TimeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool IsUpcoming { get; set; }

    [ObservableProperty]
    public partial bool IsDone { get; set; }

    [ObservableProperty]
    public partial bool IsInQueue { get; set; }

    [ObservableProperty]
    public partial string QueueText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsWatching { get; set; }

    [ObservableProperty]
    public partial bool IsPrioritized { get; set; }

    [ObservableProperty]
    public partial bool IsExcluded { get; set; }

    [ObservableProperty]
    public partial string PriorityLabel { get; set; } = Loc.T("Campaigns.Prioritize");

    [ObservableProperty]
    public partial string ExcludeLabel { get; set; } = Loc.T("Campaigns.Exclude");

    /// <summary>Position in the queue (or a high value when absent); used for sorting.</summary>
    public int QueueIndex { get; private set; } = int.MaxValue;

    /// <summary>Replaces the data after the inventory is reloaded, keeping the card.</summary>
    public void Rebind(Campaign campaign)
    {
        var sameDrops = campaign.Drops.Count == Drops.Count && campaign.Drops.Select(static d => d.Id).SequenceEqual(Drops.Select(static d => d.Id));
        Campaign = campaign;
        Drops = [.. campaign.Drops.Select(static d => new DropItemViewModel(d))];
        if (!sameDrops)
        {
            OnPropertyChanged(string.Empty);
        }
        else
        {
            OnPropertyChanged(nameof(Drops));
            OnPropertyChanged(nameof(IsLinked));
            OnPropertyChanged(nameof(NeedsNoLink));
            OnPropertyChanged(nameof(IsUnlinked));
            OnPropertyChanged(nameof(CanLink));
        }
    }

    public void Refresh(DateTimeOffset now)
    {
        IsUpcoming = CampaignRules.IsUpcoming(Campaign, now);
        IsDone = Campaign.Drops.Count > 0 && Campaign.IsFinished;
        TimeText = IsUpcoming
            ? $"{Format.StartsIn(Campaign.StartsAt, now)} · {Format.Date(Campaign.StartsAt)}"
            : $"{Format.EndsIn(Campaign.EndsAt, now)} · {Format.Date(Campaign.EndsAt)}";
        Progress = Campaign.Progress * 100;
        var total = Campaign.Drops.Count;
        ProgressText = total switch
        {
            0 => Loc.T("Campaigns.Progress.NoTimed"),
            _ when IsDone => total == 1 ? Loc.T("Campaigns.Progress.DoneOne") : Loc.T("Campaigns.Progress.DoneAll", total),
            1 => Loc.T("Campaigns.Progress.One"),
            _ => Loc.T("Campaigns.Progress.Some", Campaign.ClaimedDrops, total),
        };

        var active = IsWatching ? CampaignRules.ActiveDrop(Campaign, now) : null;
        foreach (var drop in Drops)
        {
            drop.Refresh(active?.Id == drop.Id);
        }
    }

    public void SetQueue(int index)
    {
        QueueIndex = index < 0 ? int.MaxValue : index;
        IsInQueue = index >= 0;
        QueueText = index >= 0 ? Loc.T("Campaigns.Chip.Queue", index + 1) : string.Empty;
    }

    public void SetPreferences(bool prioritized, bool excluded)
    {
        IsPrioritized = prioritized;
        IsExcluded = excluded;
        PriorityLabel = Loc.T(prioritized ? "Campaigns.Unprioritize" : "Campaigns.Prioritize");
        ExcludeLabel = Loc.T(excluded ? "Campaigns.Unexclude" : "Campaigns.Exclude");
    }

    [RelayCommand]
    private void TogglePriority() => _owner.TogglePriority(Campaign.Game.Name);

    [RelayCommand]
    private void ToggleExclude() => _owner.ToggleExclude(Campaign.Game.Name);

    [RelayCommand]
    private void OpenLink() => _owner.OpenLink(Campaign);

    [RelayCommand]
    private void OpenDetails() => _owner.Open(Campaign.DetailsUrl);
}

/// <summary>List of campaigns with filters and search.</summary>
public sealed partial class CampaignsViewModel : ObservableObject, IDisposable
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private readonly AppHost _host;
    private readonly Dictionary<string, CampaignItemViewModel> _byId = new(StringComparer.Ordinal);
    private string? _watchingId;

    public CampaignsViewModel(AppHost host)
    {
        _host = host;
        Filters =
        [
            new FilterOption(CampaignFilter.All, Loc.T("Campaigns.Filter.All")),
            new FilterOption(CampaignFilter.Queue, Loc.T("Campaigns.Filter.Queue")),
            new FilterOption(CampaignFilter.Linked, Loc.T("Campaigns.Filter.Linked")),
            new FilterOption(CampaignFilter.Unlinked, Loc.T("Campaigns.Filter.Unlinked")),
            new FilterOption(CampaignFilter.Upcoming, Loc.T("Campaigns.Filter.Upcoming")),
        ];
        SelectedFilter = Filters[0];

        host.InventoryChanged += OnInventory;
        host.PlanChanged += OnPlan;
        host.WatchingChanged += OnWatching;
        host.DropUpdated += OnDropUpdated;
        host.DropClaimed += OnDropUpdated;
        host.PreferencesChanged += OnPreferences;
        _watchingId = host.Watching?.Campaign.Id;
        OnInventory(host.Inventory);
    }

    public IReadOnlyList<FilterOption> Filters { get; }

    public ObservableCollection<CampaignItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial FilterOption SelectedFilter { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial string EmptyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UpdatedText { get; set; } = string.Empty;

    partial void OnSelectedFilterChanged(FilterOption value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void OnInventory(InventorySnapshot? snapshot)
    {
        if (snapshot is null)
        {
            _byId.Clear();
            Items.Clear();
            IsLoading = true;
            IsEmpty = false;
            UpdatedText = string.Empty;
            foreach (var filter in Filters)
            {
                filter.Count = 0;
            }

            return;
        }

        var now = DateTimeOffset.UtcNow;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var campaign in snapshot.Campaigns)
        {
            if (!CampaignRules.IsActive(campaign, now) && !CampaignRules.IsUpcoming(campaign, now))
            {
                continue;
            }

            seen.Add(campaign.Id);
            if (_byId.TryGetValue(campaign.Id, out var existing))
            {
                existing.Rebind(campaign);
            }
            else
            {
                _byId[campaign.Id] = new CampaignItemViewModel(this, campaign);
            }
        }

        foreach (var stale in _byId.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _byId.Remove(stale);
        }

        IsLoading = false;
        UpdatedText = Loc.T("Campaigns.Updated", Format.Clock(snapshot.LoadedAt));
        ApplyQueue();
        ApplyPreferenceFlags();
        foreach (var item in _byId.Values)
        {
            item.IsWatching = item.Id == _watchingId;
            item.Refresh(now);
        }

        ApplyFilter();
    }

    private void OnPlan(IReadOnlyList<Campaign> plan)
    {
        ApplyQueue();
        ApplyFilter();
    }

    private void ApplyQueue()
    {
        var plan = _host.Plan;
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < plan.Count; i++)
        {
            positions[plan[i].Id] = i;
        }

        foreach (var item in _byId.Values)
        {
            item.SetQueue(positions.GetValueOrDefault(item.Id, -1));
        }
    }

    private void OnWatching(WatchState? watch)
    {
        var id = watch?.Campaign.Id;
        if (id == _watchingId)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var affected in new[] { _watchingId, id })
        {
            if (affected is not null && _byId.TryGetValue(affected, out var item))
            {
                item.IsWatching = affected == id;
                item.Refresh(now);
            }
        }

        _watchingId = id;
    }

    private void OnDropUpdated(DropUpdate update)
    {
        if (_byId.TryGetValue(update.Campaign.Id, out var item))
        {
            item.Refresh(DateTimeOffset.UtcNow);
        }
    }

    private void OnPreferences() => ApplyPreferenceFlags();

    private void ApplyPreferenceFlags()
    {
        var priority = new HashSet<string>(_host.Settings.Priority, NameComparer);
        var excluded = new HashSet<string>(_host.Settings.Exclude, NameComparer);
        foreach (var item in _byId.Values)
        {
            item.SetPreferences(priority.Contains(item.GameName), excluded.Contains(item.GameName));
        }
    }

    /// <summary>Refreshes the time texts ("ends in…"). Called once a minute.</summary>
    public void RefreshTimes()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in Items)
        {
            item.Refresh(now);
        }
    }

    private bool Matches(CampaignItemViewModel item, CampaignFilter filter) => filter switch
    {
        CampaignFilter.Queue => item.IsInQueue,
        CampaignFilter.Linked => item.IsLinked && !item.IsUpcoming,
        CampaignFilter.Unlinked => item.IsUnlinked && !item.IsUpcoming,
        CampaignFilter.Upcoming => item.IsUpcoming,
        _ => true,
    };

    private void ApplyFilter()
    {
        foreach (var option in Filters)
        {
            option.Count = _byId.Values.Count(item => Matches(item, option.Filter));
        }

        var filter = SelectedFilter.Filter;
        var search = SearchText.Trim();
        var wanted = _byId.Values
            .Where(item => Matches(item, filter))
            .Where(item => search.Length == 0
                           || item.GameName.Contains(search, StringComparison.OrdinalIgnoreCase)
                           || item.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static item => item.QueueIndex)
            .ThenBy(static item => item.IsUpcoming)
            .ThenBy(static item => item.IsDone)
            .ThenByDescending(static item => item.IsLinked)
            .ThenBy(static item => item.IsUpcoming ? item.Campaign.StartsAt : item.Campaign.EndsAt)
            .ThenBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // The visible collection is only touched when it really changed, so the scroll position is kept.
        if (!wanted.SequenceEqual(Items))
        {
            Items.Clear();
            foreach (var item in wanted)
            {
                Items.Add(item);
            }
        }

        IsEmpty = !IsLoading && Items.Count == 0;
        EmptyText = search.Length > 0
            ? Loc.T("Campaigns.Empty.Search", search)
            : Loc.T(filter switch
            {
                CampaignFilter.Queue => "Campaigns.Empty.Queue",
                CampaignFilter.Linked => "Campaigns.Empty.Linked",
                CampaignFilter.Unlinked => "Campaigns.Empty.Unlinked",
                CampaignFilter.Upcoming => "Campaigns.Empty.Upcoming",
                _ => "Campaigns.Empty.All",
            });
    }

    internal void TogglePriority(string game)
    {
        var settings = _host.Settings;
        if (settings.Priority.RemoveAll(name => NameComparer.Equals(name, game)) == 0)
        {
            settings.Priority.Add(game);
            settings.Exclude.RemoveAll(name => NameComparer.Equals(name, game));
        }

        _host.ApplyPreferences();
    }

    internal void ToggleExclude(string game)
    {
        var settings = _host.Settings;
        if (settings.Exclude.RemoveAll(name => NameComparer.Equals(name, game)) == 0)
        {
            settings.Exclude.Add(game);
            settings.Priority.RemoveAll(name => NameComparer.Equals(name, game));
        }

        _host.ApplyPreferences();
    }

    internal void Open(string? url) => _host.OpenUrl(url);

    internal void OpenLink(Campaign campaign) => _host.OpenLinkPage(campaign);

    [RelayCommand]
    private void Reload() => _host.Send(EngineCommand.Reload);

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    public void Dispose()
    {
        _host.InventoryChanged -= OnInventory;
        _host.PlanChanged -= OnPlan;
        _host.WatchingChanged -= OnWatching;
        _host.DropUpdated -= OnDropUpdated;
        _host.DropClaimed -= OnDropUpdated;
        _host.PreferencesChanged -= OnPreferences;
    }
}
