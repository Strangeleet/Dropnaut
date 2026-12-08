using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.Core.History;
using Dropnaut.Core.Twitch;

namespace Dropnaut.App.ViewModels;

public enum HistoryTab
{
    Rewards,
    Campaigns,
}

public sealed partial class HistoryTabOption(HistoryTab tab, string label) : ObservableObject
{
    public HistoryTab Tab { get; } = tab;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial int Count { get; set; }

    public override string ToString() => Label;
}

/// <summary>A reward Twitch awarded, as a row of the list.</summary>
public sealed class RewardItemViewModel
{
    public RewardItemViewModel(RewardEntry entry)
    {
        Name = entry.Reward.Name;
        ImageUrl = entry.Reward.ImageUrl;
        HasImage = !string.IsNullOrEmpty(ImageUrl);
        CountText = entry.Reward.Count > 1 ? Loc.T("History.Reward.Times", Format.Plain(entry.Reward.Count)) : string.Empty;
        SourceText = (entry.GameName, entry.CampaignName) switch
        {
            ({ Length: > 0 } game, { Length: > 0 } campaign) => $"{game}  ·  {campaign}",
            ({ Length: > 0 } game, _) => game,
            _ => string.Empty,
        };
        TimeText = Format.Clock(entry.Reward.AwardedAt);
        Tip = Loc.T("History.Reward.Tip", Format.Date(entry.Reward.AwardedAt));
    }

    public string Name { get; }

    public string? ImageUrl { get; }

    public bool HasImage { get; }

    public string CountText { get; }

    public bool HasCount => CountText.Length > 0;

    /// <summary>Game and campaign it came from; empty when the app never saw that campaign.</summary>
    public string SourceText { get; }

    public bool HasSource => SourceText.Length > 0;

    public string TimeText { get; }

    public string Tip { get; }
}

/// <summary>The rewards of one day.</summary>
public sealed class RewardDayViewModel(string title, IReadOnlyList<RewardItemViewModel> items)
{
    public string Title { get; } = title;

    public IReadOnlyList<RewardItemViewModel> Items { get; } = items;

    public string CountText { get; } = Loc.Count("History.Day.Count", items.Count);
}

/// <summary>A drop of an ended campaign, with how it was left.</summary>
public sealed class PastDropItemViewModel
{
    public PastDropItemViewModel(PastDrop drop)
    {
        Name = drop.Name;
        ImageUrl = drop.ImageUrl;
        IsClaimed = drop.IsClaimed;
        IsUnclaimed = !drop.IsClaimed && drop.RequiredMinutes > 0 && drop.Minutes >= drop.RequiredMinutes;
        Progress = drop.Progress * 100;
        Text = drop switch
        {
            { IsClaimed: true, ClaimedAt: { } when } => Loc.T("History.Drop.ClaimedAt", Format.Date(when)),
            { IsClaimed: true } => Loc.T("Drop.Claimed"),
            _ when IsUnclaimed => Loc.T("History.Drop.Unclaimed"),
            { Minutes: > 0 } => Loc.T("History.Drop.Partial", drop.Minutes, drop.RequiredMinutes),
            _ => Loc.T("History.Drop.Missed"),
        };
    }

    public string Name { get; }

    public string? ImageUrl { get; }

    public bool IsClaimed { get; }

    /// <summary>Watched in full but never claimed.</summary>
    public bool IsUnclaimed { get; }

    public double Progress { get; }

    public string Text { get; }
}

/// <summary>Card of a campaign that is settled: completed, or ended.</summary>
public sealed partial class PastCampaignItemViewModel
{
    private readonly AppHost _host;
    private readonly string? _detailsUrl;

    public PastCampaignItemViewModel(AppHost host, PastCampaign campaign, DateTimeOffset now)
    {
        _host = host;
        // Twitch's list of campaigns only has the ones that are open: once this one has ended, its
        // entry there is gone and the list tells nothing about it.
        _detailsUrl = campaign.EndsAt <= now && TwitchPages.IsCampaignList(campaign.DetailsUrl) ? null : campaign.DetailsUrl;
        Name = campaign.Name;
        GameName = campaign.GameName;
        Initial = campaign.GameName.Length > 0 ? campaign.GameName[..1].ToUpperInvariant() : "?";
        ArtUrl = campaign.BoxArt(120, 160) ?? host.Games.BoxArt(campaign.GameName, 120, 160);
        TimeText = campaign.EndsAt <= now
            ? Loc.T("History.Campaign.Ended", Format.Date(campaign.EndsAt))
            : Format.EndsIn(campaign.EndsAt, now);
        Drops = [.. campaign.Drops.Select(static d => new PastDropItemViewModel(d))];

        var claimed = campaign.ClaimedDrops;
        IsComplete = campaign.IsComplete;
        IsPartial = !IsComplete && claimed > 0;
        IsMissed = claimed == 0;
        SummaryText = IsComplete
            ? Loc.T("History.Campaign.Complete")
            : claimed > 0
                ? Loc.T("History.Campaign.Partial", claimed, campaign.Drops.Count)
                : Loc.T("History.Campaign.None");

        // A drop watched in full can still be claimed on Twitch for a day after the campaign ends.
        var deadline = campaign.EndsAt + DropHistory.ClaimGrace;
        CanStillClaim = now < deadline && Drops.Any(static d => d.IsUnclaimed);
        ClaimText = CanStillClaim ? Loc.T("History.Campaign.ClaimUntil", Format.When(deadline, now)) : string.Empty;
    }

    public string Name { get; }

    public string GameName { get; }

    public string Initial { get; }

    public string? ArtUrl { get; }

    /// <summary>"ended Dec 7, 07:59", or "ends in 3 d" for a completed campaign that is still running.</summary>
    public string TimeText { get; }

    public string SummaryText { get; }

    public bool IsComplete { get; }

    public bool IsPartial { get; }

    public bool IsMissed { get; }

    public bool CanStillClaim { get; }

    public string ClaimText { get; }

    public bool HasDetails => !string.IsNullOrEmpty(_detailsUrl);

    public IReadOnlyList<PastDropItemViewModel> Drops { get; }

    [RelayCommand]
    private void OpenDetails() => _host.OpenUrl(_detailsUrl);

    [RelayCommand]
    private void OpenInventory() => _host.OpenUrl(HistoryViewModel.InventoryUrl);
}

/// <summary>
/// What was earned: every reward Twitch awarded to the account, and the campaigns that ended
/// or were completed, with the state each drop was left in.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject, IDisposable
{
    /// <summary>Twitch's own page with the drops waiting to be claimed.</summary>
    public const string InventoryUrl = "https://www.twitch.tv/drops/inventory";

    private readonly AppHost _host;
    private readonly HistoryTabOption _rewardsTab = new(HistoryTab.Rewards, Loc.T("History.Tab.Rewards"));
    private readonly HistoryTabOption _campaignsTab = new(HistoryTab.Campaigns, Loc.T("History.Tab.Campaigns"));
    private bool _isActive;
    private bool _isStale = true;
    private DateOnly _builtOn;

    public HistoryViewModel(AppHost host)
    {
        _host = host;
        Tabs = [_rewardsTab, _campaignsTab];
        SelectedTab = _rewardsTab;
        host.HistoryChanged += OnHistoryChanged;
        host.GameArtChanged += OnHistoryChanged;
        Count();
    }

    public IReadOnlyList<HistoryTabOption> Tabs { get; }

    public ObservableCollection<RewardDayViewModel> Days { get; } = [];

    public ObservableCollection<PastCampaignItemViewModel> Campaigns { get; } = [];

    [ObservableProperty]
    public partial HistoryTabOption SelectedTab { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsRewards { get; set; } = true;

    [ObservableProperty]
    public partial bool IsCampaigns { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial string EmptyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NoteText { get; set; } = string.Empty;

    /// <summary>
    /// The page came on screen or left it. Off screen nothing is built: the lists are put together
    /// when the page is opened, and kept current while it stays open.
    /// </summary>
    public void SetActive(bool active)
    {
        _isActive = active;
        if (active)
        {
            Refresh();
        }
    }

    /// <summary>Rebuilds when something changed, or when the day did ("Today" moves on).</summary>
    public void Refresh()
    {
        if (_isActive && (_isStale || _builtOn != Today() || HasNewlyEnded()))
        {
            Rebuild();
        }
    }

    partial void OnSelectedTabChanged(HistoryTabOption value)
    {
        // The list clears the selection for a moment while it is rebuilt.
        if (value is null)
        {
            return;
        }

        IsRewards = value.Tab == HistoryTab.Rewards;
        IsCampaigns = value.Tab == HistoryTab.Campaigns;
        UpdateTexts();
    }

    partial void OnSearchTextChanged(string value) => Rebuild();

    private void OnHistoryChanged()
    {
        _isStale = true;
        if (_isActive)
        {
            Rebuild();
        }
        else
        {
            Count();
        }
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

    private bool HasNewlyEnded() => _host.History.Finished().Count != _campaignsTab.Count && SearchText.Trim().Length == 0;

    private void Count()
    {
        _rewardsTab.Count = _host.History.Rewards().Count;
        _campaignsTab.Count = _host.History.Finished().Count;
    }

    private void Rebuild()
    {
        var now = DateTimeOffset.UtcNow;
        var search = SearchText.Trim();
        var rewards = _host.History.Rewards();
        var ended = _host.History.Finished();
        _rewardsTab.Count = rewards.Count;
        _campaignsTab.Count = ended.Count;

        Days.Clear();
        foreach (var day in rewards
            .Where(r => Matches(search, r.Reward.Name, r.GameName, r.CampaignName))
            .GroupBy(static r => DateOnly.FromDateTime(r.Reward.AwardedAt.ToLocalTime().DateTime)))
        {
            Days.Add(new RewardDayViewModel(DayTitle(day.Key), [.. day.Select(static r => new RewardItemViewModel(r))]));
        }

        Campaigns.Clear();
        foreach (var campaign in ended)
        {
            if (Matches(search, campaign.Name, campaign.GameName) || campaign.Drops.Any(d => Matches(search, d.Name)))
            {
                Campaigns.Add(new PastCampaignItemViewModel(_host, campaign, now));
            }
        }

        _isStale = false;
        _builtOn = Today();
        UpdateTexts();
    }

    private void UpdateTexts()
    {
        var search = SearchText.Trim();
        var shown = IsRewards ? Days.Count : Campaigns.Count;
        IsEmpty = shown == 0;
        EmptyText = search.Length > 0
            ? Loc.T("History.Empty.Search", search)
            : Loc.T(IsRewards ? "History.Empty.Rewards" : "History.Empty.Campaigns");
        NoteText = IsEmpty
            ? string.Empty
            : Loc.T(IsRewards ? "History.Note.Rewards" : "History.Note.Campaigns", (int)DropHistory.Retention.TotalDays);
    }

    private static bool Matches(string search, params string?[] texts) =>
        search.Length == 0 || texts.Any(t => t is not null && t.Contains(search, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>"Today", "Yesterday", "Saturday, Dec 6" or, for another year, "Dec 6, 2025".</summary>
    private static string DayTitle(DateOnly day)
    {
        var today = Today();
        if (day == today)
        {
            return Loc.T("History.Today");
        }

        if (day == today.AddDays(-1))
        {
            return Loc.T("History.Yesterday");
        }

        var pattern = Loc.T(day.Year == today.Year ? "Format.Day" : "Format.DayYear");
        string text;
        try
        {
            text = day.ToString(pattern, Loc.Culture);
        }
        catch (FormatException)
        {
            text = day.ToString("D", Loc.Culture);
        }

        return text.Length > 0 ? string.Concat(text[..1].ToUpper(Loc.Culture), text.AsSpan(1)) : text;
    }

    public void Dispose()
    {
        _host.HistoryChanged -= OnHistoryChanged;
        _host.GameArtChanged -= OnHistoryChanged;
    }
}
