using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.Core.Config;
using Dropnaut.Core.Engine;
using Dropnaut.Core.Model;

namespace Dropnaut.App.ViewModels;

public sealed partial class PriorityItemViewModel(PriorityViewModel owner, string name) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>Letter shown in place of the box art while there is none.</summary>
    public string Initial { get; } = GameText.Initial(name);

    [ObservableProperty]
    public partial string Position { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCampaign { get; set; }

    [ObservableProperty]
    public partial string? ArtUrl { get; set; }

    [ObservableProperty]
    public partial bool CanMoveUp { get; set; }

    [ObservableProperty]
    public partial bool CanMoveDown { get; set; }

    [RelayCommand]
    private void MoveUp() => owner.Move(Name, -1);

    [RelayCommand]
    private void MoveDown() => owner.Move(Name, +1);

    [RelayCommand]
    private void MoveTop() => owner.MoveToTop(Name);

    [RelayCommand]
    private void Remove() => owner.RemovePriority(Name);
}

public sealed partial class ExcludedItemViewModel(PriorityViewModel owner, string name) : ObservableObject
{
    public string Name { get; } = name;

    public string Initial { get; } = GameText.Initial(name);

    [ObservableProperty]
    public partial string? ArtUrl { get; set; }

    [RelayCommand]
    private void Remove() => owner.RemoveExcluded(Name);
}

public sealed class ModeOption(PriorityMode mode, string title, string description)
{
    public PriorityMode Mode { get; } = mode;

    public string Title { get; } = title;

    public string Description { get; } = description;

    public override string ToString() => Title;
}

/// <summary>A game offered in a game picker: name, box art and what is known about its campaigns.</summary>
public sealed class GameOptionViewModel(string name, string? artUrl, string detail, bool hasCampaign)
{
    public string Name { get; } = name;

    public string Initial { get; } = GameText.Initial(name);

    public string? ArtUrl { get; } = artUrl;

    public string Detail { get; } = detail;

    public bool HasCampaign { get; } = hasCampaign;

    public override string ToString() => Name;
}

/// <summary>
/// Drop-down to choose a game among the ones Twitch has campaigns for, with a search box. Only a
/// game from the list can be chosen: there is no free text.
/// </summary>
public sealed partial class GamePickerViewModel(string placeholder, Action<string> picked) : ObservableObject
{
    private IReadOnlyList<GameOptionViewModel> _all = [];
    private bool _inventoryLoaded;

    public string Placeholder { get; } = placeholder;

    public ObservableCollection<GameOptionViewModel> Options { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Message shown instead of the list (still loading, nothing to add, no match).</summary>
    [ObservableProperty]
    public partial string Note { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => Filter();

    public void SetOptions(IReadOnlyList<GameOptionViewModel> options, bool inventoryLoaded)
    {
        _all = options;
        _inventoryLoaded = inventoryLoaded;
        Filter();
    }

    private void Filter()
    {
        var search = SearchText.Trim();
        var wanted = search.Length == 0
            ? _all
            : [.. _all.Where(option => option.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))];
        if (!wanted.SequenceEqual(Options))
        {
            Options.Clear();
            foreach (var option in wanted)
            {
                Options.Add(option);
            }
        }

        Note = wanted.Count > 0
            ? string.Empty
            : !_inventoryLoaded ? Loc.T("Priority.Picker.Loading")
            : search.Length > 0 ? Loc.T("Priority.Picker.NoMatch", search)
            : Loc.T("Priority.Picker.Empty");
    }

    public void Pick(GameOptionViewModel option)
    {
        SearchText = string.Empty;
        picked(option.Name);
    }

    /// <summary>Enter in the search box takes the first game of the list.</summary>
    public bool PickFirst()
    {
        if (Options.Count == 0)
        {
            return false;
        }

        Pick(Options[0]);
        return true;
    }
}

internal static class GameText
{
    public static string Initial(string name)
    {
        foreach (var character in name)
        {
            if (char.IsLetterOrDigit(character))
            {
                return char.ToUpperInvariant(character).ToString();
            }
        }

        return "?";
    }
}

/// <summary>The priority list, the exclusions and the selection mode.</summary>
public sealed partial class PriorityViewModel : ObservableObject, IDisposable
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private readonly AppHost _host;
    private bool _loading;

    public PriorityViewModel(AppHost host)
    {
        _host = host;
        Modes =
        [
            new ModeOption(PriorityMode.PriorityOnly, Loc.T("Priority.Mode.Only.Title"), Loc.T("Priority.Mode.Only.Detail")),
            new ModeOption(PriorityMode.EndingSoonest, Loc.T("Priority.Mode.Ending.Title"), Loc.T("Priority.Mode.Ending.Detail")),
            new ModeOption(PriorityMode.LowAvailabilityFirst, Loc.T("Priority.Mode.Tight.Title"), Loc.T("Priority.Mode.Tight.Detail")),
        ];
        // Starts on the saved choice: any other value set here would count as the user picking it.
        SelectedMode = Modes.FirstOrDefault(option => option.Mode == host.Settings.PriorityMode) ?? Modes[0];
        PriorityPicker = new GamePickerViewModel(Loc.T("Priority.Add.Placeholder"), AddPriority);
        ExcludedPicker = new GamePickerViewModel(Loc.T("Priority.Excluded.Placeholder"), AddExcluded);
        host.PreferencesChanged += Load;
        host.InventoryChanged += OnInventory;
        host.GameArtChanged += RefreshDetails;
        Load();
    }

    public ObservableCollection<PriorityItemViewModel> Priority { get; } = [];

    public ObservableCollection<ExcludedItemViewModel> Excluded { get; } = [];

    public GamePickerViewModel PriorityPicker { get; }

    public GamePickerViewModel ExcludedPicker { get; }

    public IReadOnlyList<ModeOption> Modes { get; }

    [ObservableProperty]
    public partial ModeOption SelectedMode { get; set; }

    [ObservableProperty]
    public partial bool HasPriority { get; set; }

    [ObservableProperty]
    public partial bool HasExcluded { get; set; }

    partial void OnSelectedModeChanged(ModeOption value)
    {
        if (_loading || _host.Settings.PriorityMode == value.Mode)
        {
            return;
        }

        _host.Settings.PriorityMode = value.Mode;
        _host.ApplyPreferences();
    }

    private void OnInventory(InventorySnapshot? snapshot) => RefreshDetails();

    private void Load()
    {
        _loading = true;
        try
        {
            var settings = _host.Settings;
            if (!Priority.Select(static item => item.Name).SequenceEqual(settings.Priority))
            {
                Priority.Clear();
                foreach (var name in settings.Priority)
                {
                    Priority.Add(new PriorityItemViewModel(this, name));
                }
            }

            if (!Excluded.Select(static item => item.Name).SequenceEqual(settings.Exclude))
            {
                Excluded.Clear();
                foreach (var name in settings.Exclude)
                {
                    Excluded.Add(new ExcludedItemViewModel(this, name));
                }
            }

            SelectedMode = Modes.FirstOrDefault(option => option.Mode == settings.PriorityMode) ?? Modes[0];
            HasPriority = Priority.Count > 0;
            HasExcluded = Excluded.Count > 0;
        }
        finally
        {
            _loading = false;
        }

        RefreshDetails();
    }

    /// <summary>Fills in each game with what is known about its campaigns and renews the pickers.</summary>
    private void RefreshDetails()
    {
        var now = DateTimeOffset.UtcNow;
        var campaigns = _host.Inventory?.Campaigns ?? [];
        var active = campaigns.Where(campaign => CampaignRules.IsActive(campaign, now)).ToLookup(static campaign => campaign.Game.Name, NameComparer);
        var upcoming = campaigns.Where(campaign => CampaignRules.IsUpcoming(campaign, now)).ToLookup(static campaign => campaign.Game.Name, NameComparer);
        var loaded = _host.Inventory is not null;

        for (var i = 0; i < Priority.Count; i++)
        {
            var item = Priority[i];
            item.Position = Format.Plain(i + 1);
            item.CanMoveUp = i > 0;
            item.CanMoveDown = i < Priority.Count - 1;
            item.HasCampaign = active[item.Name].Any();
            item.ArtUrl = ArtOf(item.Name, active, upcoming, 72, 96);
            item.Detail = loaded ? Describe(item.Name, active, upcoming, now) : string.Empty;
        }

        foreach (var item in Excluded)
        {
            item.ArtUrl = ArtOf(item.Name, active, upcoming, 48, 64);
        }

        // Every game with a current or upcoming campaign that is on neither list yet.
        var taken = new HashSet<string>(_host.Settings.Priority.Concat(_host.Settings.Exclude), NameComparer);
        var options = campaigns
            .Where(campaign => !CampaignRules.IsExpired(campaign, now))
            .Select(static campaign => campaign.Game)
            .DistinctBy(static game => game.Name, NameComparer)
            .Where(game => !taken.Contains(game.Name))
            .OrderBy(static game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(game => new GameOptionViewModel(
                game.Name,
                game.BoxArt(72, 96) ?? _host.Games.BoxArt(game.Name, 72, 96),
                Describe(game.Name, active, upcoming, now),
                active[game.Name].Any()))
            .ToList();
        PriorityPicker.SetOptions(options, loaded);
        ExcludedPicker.SetOptions(options, loaded);
    }

    /// <summary>Box art from a campaign of the game, or from the catalog when it has none right now.</summary>
    private string? ArtOf(string name, ILookup<string, Campaign> active, ILookup<string, Campaign> upcoming, int width, int height) =>
        (active[name].FirstOrDefault() ?? upcoming[name].FirstOrDefault())?.Game.BoxArt(width, height)
        ?? _host.Games.BoxArt(name, width, height);

    private static string Describe(string name, ILookup<string, Campaign> active, ILookup<string, Campaign> upcoming, DateTimeOffset now)
    {
        var current = active[name].ToList();
        if (current.Count > 0)
        {
            var count = Loc.Count("Priority.Item.Active", current.Count);
            if (current.All(static campaign => campaign.IsFinished))
            {
                return Loc.T("Priority.Item.AllClaimed", count);
            }

            var link = current.Any(static campaign => campaign.IsLinked) ? "Priority.Item.Linked"
                : current.All(static campaign => campaign.NeedsNoLink) ? "Priority.Item.NoLink"
                : "Priority.Item.Unlinked";
            return Loc.T(link, count);
        }

        return upcoming[name].Any()
            ? Loc.T("Priority.Item.Upcoming", Format.StartsIn(upcoming[name].Min(static campaign => campaign.StartsAt), now))
            : Loc.T("Priority.Item.None");
    }

    private void Commit() => _host.ApplyPreferences();

    internal void Move(string name, int offset)
    {
        var list = _host.Settings.Priority;
        var index = list.FindIndex(item => NameComparer.Equals(item, name));
        var target = index + offset;
        if (index < 0 || target < 0 || target >= list.Count)
        {
            return;
        }

        (list[index], list[target]) = (list[target], list[index]);
        Priority.Move(index, target);
        Commit();
    }

    internal void MoveToTop(string name)
    {
        var list = _host.Settings.Priority;
        var index = list.FindIndex(item => NameComparer.Equals(item, name));
        if (index <= 0)
        {
            return;
        }

        var value = list[index];
        list.RemoveAt(index);
        list.Insert(0, value);
        Priority.Move(index, 0);
        Commit();
    }

    internal void RemovePriority(string name)
    {
        _host.Settings.Priority.RemoveAll(item => NameComparer.Equals(item, name));
        Commit();
    }

    internal void RemoveExcluded(string name)
    {
        _host.Settings.Exclude.RemoveAll(item => NameComparer.Equals(item, name));
        Commit();
    }

    private void AddPriority(string name)
    {
        var settings = _host.Settings;
        if (!settings.Priority.Contains(name, NameComparer))
        {
            settings.Priority.Add(name);
            settings.Exclude.RemoveAll(item => NameComparer.Equals(item, name));
            Commit();
        }
    }

    private void AddExcluded(string name)
    {
        var settings = _host.Settings;
        if (!settings.Exclude.Contains(name, NameComparer))
        {
            settings.Exclude.Add(name);
            settings.Priority.RemoveAll(item => NameComparer.Equals(item, name));
            Commit();
        }
    }

    public void Dispose()
    {
        _host.PreferencesChanged -= Load;
        _host.InventoryChanged -= OnInventory;
        _host.GameArtChanged -= RefreshDetails;
    }
}
