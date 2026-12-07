using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.Core;
using Dropnaut.Core.Engine;

namespace Dropnaut.App.ViewModels;

/// <summary>Overall window state: navigation, status bar and tray text.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int TrayTextLimit = 120;
    private static readonly TimeSpan FastTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SlowTick = TimeSpan.FromSeconds(15);

    private readonly AppHost _host;
    private readonly DispatcherTimer _timer;
    private readonly object[] _pages;
    private readonly string[] _titles =
    [
        Loc.T("Nav.Home"), Loc.T("Nav.Campaigns"), Loc.T("Nav.Priority"), Loc.T("Nav.History"), Loc.T("Nav.Activity"),
        Loc.T("Nav.Settings"),
    ];

    private DateTimeOffset _lastSlowRefresh = DateTimeOffset.UtcNow;
    private DateTimeOffset _lastTimesRefresh = DateTimeOffset.UtcNow;
    private bool _isWindowVisible;

    public MainViewModel(AppHost host)
    {
        _host = host;
        Home = new HomeViewModel(host);
        Campaigns = new CampaignsViewModel(host);
        Priority = new PriorityViewModel(host);
        History = new HistoryViewModel(host);
        Activity = new ActivityViewModel(host);
        Updates = new UpdateViewModel(host);
        Settings = new SettingsViewModel(host, Updates);
        Login = new LoginViewModel(host);
        _pages = [Home, Campaigns, Priority, History, Activity, Settings];
        CurrentPage = Home;
        PageTitle = _titles[0];

        foreach (var entry in Activity.Entries.Take(6).Reverse())
        {
            Home.AddRecent(entry.Entry);
        }

        Activity.EntryShown += Home.AddRecent;
        Home.PropertyChanged += OnHomeChanged;

        host.SessionChanged += OnSession;
        host.StatusChanged += OnStatus;
        host.RealtimeChanged += OnRealtime;
        OnSession(host.Session);
        OnStatus(host.Status);
        OnRealtime(host.IsRealtimeConnected);

        // One cheap timer keeps every clock-dependent text current. It runs each second only
        // while the window is on screen; hidden in the tray, the tooltip needs far less.
        _timer = new DispatcherTimer(SlowTick, DispatcherPriority.Background, OnTick);
        _timer.Start();
    }

    public string AppName { get; } = AppInfo.Name;

    public string VersionText { get; } = "v" + AppInfo.Version;

    public HomeViewModel Home { get; }

    public CampaignsViewModel Campaigns { get; }

    public PriorityViewModel Priority { get; }

    public HistoryViewModel History { get; }

    public ActivityViewModel Activity { get; }

    public SettingsViewModel Settings { get; }

    public UpdateViewModel Updates { get; }

    /// <summary>Whether this build has a "support the app" page to open.</summary>
    public bool HasSupport { get; } = AppInfo.SupportUrl.Length > 0;

    public LoginViewModel Login { get; }

    [ObservableProperty]
    public partial int SelectedIndex { get; set; }

    [ObservableProperty]
    public partial object CurrentPage { get; set; }

    [ObservableProperty]
    public partial string PageTitle { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = Loc.T("Status.Starting");

    [ObservableProperty]
    public partial bool IsWatching { get; set; }

    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    [ObservableProperty]
    public partial bool IsTroubled { get; set; }

    [ObservableProperty]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty]
    public partial string AccountName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccountInitial { get; set; } = "?";

    [ObservableProperty]
    public partial bool IsRealtimeConnected { get; set; }

    [ObservableProperty]
    public partial string RealtimeText { get; set; } = Loc.T("Realtime.Disconnected");

    /// <summary>What the short text means, for whoever hovers over it.</summary>
    [ObservableProperty]
    public partial string RealtimeTip { get; set; } = Loc.T("Realtime.Disconnected.Tip");

    [ObservableProperty]
    public partial string PauseLabel { get; set; } = Loc.T("Action.Pause");

    [ObservableProperty]
    public partial string TrayToolTip { get; set; } = AppInfo.Name;

    /// <summary>Whether the window is on screen; hidden, the per-second refresh is switched off.</summary>
    public bool IsWindowVisible
    {
        get => _isWindowVisible;
        set
        {
            if (_isWindowVisible == value)
            {
                return;
            }

            _isWindowVisible = value;
            _timer.Interval = value ? FastTick : SlowTick;
            if (value)
            {
                Home.Refresh();
            }
        }
    }

    partial void OnSelectedIndexChanged(int value)
    {
        if (value >= 0 && value < _pages.Length)
        {
            CurrentPage = _pages[value];
            PageTitle = _titles[value];
            if (ReferenceEquals(CurrentPage, Home))
            {
                Home.Refresh();
            }

            History.SetActive(ReferenceEquals(CurrentPage, History));
        }
    }

    private void OnHomeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HomeViewModel.Summary))
        {
            UpdateTray();
        }
    }

    private void OnSession(SessionView session)
    {
        IsSignedIn = session.Phase == SessionPhase.SignedIn;
        AccountName = session.Login ?? string.Empty;
        AccountInitial = string.IsNullOrEmpty(session.Login) ? "?" : session.Login[..1].ToUpperInvariant();
        if (!IsSignedIn)
        {
            StatusText = session.Phase switch
            {
                SessionPhase.Offline => Loc.T("Status.Offline"),
                SessionPhase.NeedsLogin => Loc.T("Status.SignedOut"),
                _ => Loc.T("Status.Connecting"),
            };
            IsWatching = false;
            IsTroubled = session.Phase == SessionPhase.Offline;
            UpdateTray();
        }
    }

    private void OnStatus(EngineStatus status)
    {
        if (!IsSignedIn)
        {
            return;
        }

        IsWatching = status.Phase == EnginePhase.Watching;
        IsPaused = status.Phase == EnginePhase.Paused;
        IsTroubled = status.Phase == EnginePhase.Recovering;
        PauseLabel = Loc.T(IsPaused ? "Action.Resume" : "Action.Pause");
        StatusText = Loc.T(status.Phase switch
        {
            EnginePhase.Watching => "Status.Watching",
            EnginePhase.Paused => "Status.Paused",
            EnginePhase.Idle => "Status.Idle",
            EnginePhase.Recovering => "Status.Recovering",
            EnginePhase.LoadingInventory => "Status.LoadingInventory",
            EnginePhase.SelectingChannel => "Status.SelectingChannel",
            EnginePhase.Stopped => "Status.Stopped",
            _ => "Status.Starting",
        });
        UpdateTray();
    }

    private void OnRealtime(bool connected)
    {
        IsRealtimeConnected = connected;
        RealtimeText = Loc.T(connected ? "Realtime.Connected" : "Realtime.Disconnected");
        RealtimeTip = Loc.T(connected ? "Realtime.Connected.Tip" : "Realtime.Disconnected.Tip");
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastSlowRefresh >= SlowTick)
        {
            _lastSlowRefresh = now;
            Home.Refresh();
        }
        else if (_isWindowVisible && ReferenceEquals(CurrentPage, Home))
        {
            Home.Tick(now);
        }

        if (now - _lastTimesRefresh >= TimeSpan.FromMinutes(1))
        {
            _lastTimesRefresh = now;
            Campaigns.RefreshTimes();
            History.Refresh();
        }
    }

    private void UpdateTray()
    {
        var text = IsSignedIn ? $"{AppInfo.Name} · {Home.Summary}" : $"{AppInfo.Name} · {StatusText}";
        TrayToolTip = text.Length <= TrayTextLimit ? text : string.Concat(text.AsSpan(0, TrayTextLimit - 1), "…");
    }

    public void Navigate(int index) => SelectedIndex = index;

    [RelayCommand]
    private void TogglePause() => _host.TogglePause();

    [RelayCommand]
    private void Reload() => _host.Send(EngineCommand.Reload);

    [RelayCommand]
    private void ShowSettings() => SelectedIndex = _pages.Length - 1;

    [RelayCommand]
    private void OpenSupport() => _host.OpenUrl(AppInfo.SupportUrl);

    public void Dispose()
    {
        _timer.Stop();
        _host.SessionChanged -= OnSession;
        _host.StatusChanged -= OnStatus;
        _host.RealtimeChanged -= OnRealtime;
        Activity.EntryShown -= Home.AddRecent;
        Home.PropertyChanged -= OnHomeChanged;
        Home.Dispose();
        Campaigns.Dispose();
        Priority.Dispose();
        History.Dispose();
        Activity.Dispose();
        Settings.Dispose();
        Updates.Dispose();
        Login.Dispose();
    }
}
