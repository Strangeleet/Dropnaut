using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.Core;
using Dropnaut.Core.Config;

namespace Dropnaut.App.ViewModels;

public sealed record NotificationStyleOption(NotificationStyle Style, string Label)
{
    public override string ToString() => Label;
}

public sealed record CloseActionOption(CloseAction Action, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Application settings. Every change is saved right away.</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppHost _host;
    private bool _loading = true;

    public SettingsViewModel(AppHost host, UpdateViewModel updates)
    {
        _host = host;
        Updates = updates;
        var settings = host.Settings;
        IncludeBadgesAndEmotes = settings.IncludeBadgesAndEmotes;
        VerifyChannelDrops = settings.VerifyChannelDrops;
        MinimizeToTray = settings.MinimizeToTray;
        Notifications = settings.Notifications;
        StartWithWindows = settings.StartWithWindows;
        StartHiddenWithWindows = settings.StartHiddenWithWindows;
        CloseActions =
        [
            new CloseActionOption(CloseAction.Ask, Loc.T("Settings.CloseAction.Ask")),
            new CloseActionOption(CloseAction.Tray, Loc.T("Settings.CloseAction.Tray")),
            new CloseActionOption(CloseAction.Exit, Loc.T("Settings.CloseAction.Exit")),
        ];
        SelectedCloseAction = CloseActions.First(option => option.Action == settings.CloseAction);
        DataFolder = host.Paths.DataDirectory;

        Languages = Loc.Languages;
        SelectedLanguage = Languages.FirstOrDefault(static option => option.Code == Loc.Language) ?? Languages[0];
        NotificationStyles =
        [
            new NotificationStyleOption(NotificationStyle.App, Loc.T("Settings.NotifyStyle.App")),
            new NotificationStyleOption(NotificationStyle.Windows, Loc.T("Settings.NotifyStyle.Windows")),
        ];
        SelectedNotificationStyle = NotificationStyles.First(option => option.Style == settings.NotificationStyle);
        NotificationStyleNote = settings.NotificationStyle == NotificationStyle.Windows ? Loc.T("Settings.NotifyStyle.WindowsNote") : string.Empty;
        _loading = false;

        host.SessionChanged += OnSession;
        OnSession(host.Session);
    }

    /// <summary>Opens the file picker to choose a session to import; assigned by the window.</summary>
    public Func<Task<string?>>? PickSessionFile { get; set; }

    public string AppTitle { get; } = $"{AppInfo.Name} {AppInfo.Version}";

    public UpdateViewModel Updates { get; }

    public bool HasSupport { get; } = AppInfo.SupportUrl.Length > 0;

    public bool HasRepository { get; } = AppInfo.Repository.Length > 0;

    public string DataFolder { get; }

    public IReadOnlyList<LanguageOption> Languages { get; }

    public IReadOnlyList<NotificationStyleOption> NotificationStyles { get; }

    public IReadOnlyList<CloseActionOption> CloseActions { get; }

    [ObservableProperty]
    public partial bool IncludeBadgesAndEmotes { get; set; }

    [ObservableProperty]
    public partial bool VerifyChannelDrops { get; set; }

    [ObservableProperty]
    public partial bool MinimizeToTray { get; set; }

    [ObservableProperty]
    public partial CloseActionOption SelectedCloseAction { get; set; }

    [ObservableProperty]
    public partial bool StartHiddenWithWindows { get; set; }

    [ObservableProperty]
    public partial bool Notifications { get; set; }

    [ObservableProperty]
    public partial NotificationStyleOption SelectedNotificationStyle { get; set; }

    [ObservableProperty]
    public partial string NotificationStyleNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial LanguageOption SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial bool StartWithWindows { get; set; }

    [ObservableProperty]
    public partial string StartWithWindowsNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccountText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty]
    public partial string CacheNote { get; set; } = string.Empty;

    partial void OnIncludeBadgesAndEmotesChanged(bool value) => StoreAndApply(settings => settings.IncludeBadgesAndEmotes = value);

    partial void OnVerifyChannelDropsChanged(bool value) => StoreAndApply(settings => settings.VerifyChannelDrops = value);

    partial void OnMinimizeToTrayChanged(bool value) => Store(settings => settings.MinimizeToTray = value);

    partial void OnSelectedCloseActionChanged(CloseActionOption value)
    {
        if (value is not null)
        {
            Store(settings => settings.CloseAction = value.Action);
        }
    }

    /// <summary>
    /// Shows the choice again after it changed somewhere else: the question asked when the window
    /// is closed can store the answer.
    /// </summary>
    public void ReloadCloseAction()
    {
        var wasLoading = _loading;
        _loading = true;
        SelectedCloseAction = CloseActions.First(option => option.Action == _host.Settings.CloseAction);
        _loading = wasLoading;
    }

    partial void OnNotificationsChanged(bool value) => Store(settings => settings.Notifications = value);

    partial void OnSelectedNotificationStyleChanged(NotificationStyleOption value)
    {
        if (_loading || value is null || _host.Settings.NotificationStyle == value.Style)
        {
            return;
        }

        if (value.Style == NotificationStyle.Windows)
        {
            // Windows only shows notifications of apps it knows by name. The app is registered for
            // the current user here, and only because the user asked for this style. The demo
            // writes nothing outside its own folder, so there the app's own style is shown instead.
            if (!_host.IsDemo && !WindowsNotifications.Register(_host.Paths.DataDirectory))
            {
                NotificationStyleNote = Loc.T("Settings.NotifyStyle.Failed");
                _loading = true;
                SelectedNotificationStyle = NotificationStyles[0];
                _loading = false;
                return;
            }

            NotificationStyleNote = Loc.T("Settings.NotifyStyle.WindowsNote");
        }
        else
        {
            if (!_host.IsDemo)
            {
                WindowsNotifications.Unregister();
            }

            NotificationStyleNote = string.Empty;
        }

        Store(settings => settings.NotificationStyle = value.Style);
    }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (_loading || value is null)
        {
            return;
        }

        // Changing language rebuilds the window this control lives in: let the selection finish first.
        var code = value.Code;
        Dispatcher.UIThread.Post(() => _host.SetLanguage(code));
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        // The Windows sign-in entry is only written here, and only because the user asked for it
        // (and never by the demo, which only pretends).
        if (_host.IsDemo || StartupRegistration.Apply(value, StartHiddenWithWindows))
        {
            StartWithWindowsNote = StartNote(value, StartHiddenWithWindows);
            Store(settings => settings.StartWithWindows = value);
        }
        else
        {
            StartWithWindowsNote = Loc.T("Settings.StartWithWindows.Failed");
            _loading = true;
            StartWithWindows = !value;
            _loading = false;
        }
    }

    partial void OnStartHiddenWithWindowsChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        // The entry carries how to start, so it is written again: only while the user has
        // "start with Windows" on, and only because they changed this option.
        if (!StartWithWindows || _host.IsDemo || StartupRegistration.Apply(enabled: true, hidden: value))
        {
            StartWithWindowsNote = StartNote(StartWithWindows, value);
            Store(settings => settings.StartHiddenWithWindows = value);
        }
        else
        {
            StartWithWindowsNote = Loc.T("Settings.StartWithWindows.Failed");
            _loading = true;
            StartHiddenWithWindows = !value;
            _loading = false;
        }
    }

    private static string StartNote(bool enabled, bool hidden) => !enabled
        ? string.Empty
        : Loc.T(hidden ? "Settings.StartWithWindows.On" : "Settings.StartWithWindows.OnShown");

    private void Store(Action<AppSettings> change)
    {
        if (_loading)
        {
            return;
        }

        change(_host.Settings);
        _host.SaveSettings();
    }

    /// <summary>For options the engine works with: saved and handed over to it.</summary>
    private void StoreAndApply(Action<AppSettings> change)
    {
        if (_loading)
        {
            return;
        }

        change(_host.Settings);
        _host.ApplyPreferences();
    }

    private void OnSession(SessionView session)
    {
        IsSignedIn = session.Phase == SessionPhase.SignedIn;
        AccountText = IsSignedIn ? Loc.T("Settings.Account.SignedIn", session.Login) : Loc.T("Settings.Account.SignedOut");
    }

    [RelayCommand]
    private void SendTestNotification() => _host.SendTestNotification();

    [RelayCommand]
    private void OpenSupport() => _host.OpenUrl(AppInfo.SupportUrl);

    [RelayCommand]
    private void OpenRepository() => _host.OpenUrl("https://github.com/" + AppInfo.Repository);

    [RelayCommand]
    private Task SignOutAsync() => _host.SignOutAsync();

    [RelayCommand]
    private async Task ImportSessionAsync()
    {
        if (PickSessionFile is null)
        {
            return;
        }

        if (await PickSessionFile() is { Length: > 0 } path)
        {
            await _host.ImportSessionAsync(path);
        }
    }

    [RelayCommand]
    private void OpenDataFolder() => _host.OpenFolder(_host.Paths.DataDirectory);

    [RelayCommand]
    private void OpenLogFolder() => _host.OpenFolder(_host.Paths.LogDirectory);

    [RelayCommand]
    private async Task ClearImageCacheAsync()
    {
        var freed = await Task.Run(_host.Images.Clear);
        CacheNote = freed > 0 ? Loc.T("Settings.Data.Freed", Format.Bytes(freed)) : Loc.T("Settings.Data.AlreadyEmpty");
    }

    public void Dispose() => _host.SessionChanged -= OnSession;
}
