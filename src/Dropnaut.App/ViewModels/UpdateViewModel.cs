using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.Core;

namespace Dropnaut.App.ViewModels;

/// <summary>Update state for the window's top bar and the Settings page.</summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(2);

    private readonly AppHost _host;
    private bool _loading = true;
    private string? _pageUrl;
    private int _copies;

    public UpdateViewModel(AppHost host)
    {
        _host = host;
        IsSupported = host.CanUpdate;
        IsWinget = host.Winget is not null;
        WingetCommand = host.Winget?.UpgradeCommand ?? string.Empty;
        CheckAutomatically = host.Settings.CheckForUpdates;
        InstallAutomatically = host.Settings.AutoInstallUpdates;
        _loading = false;
        IsUpdatedNoticeVisible = host.UpdatedTo is not null;
        UpdatedText = host.UpdatedTo is { } version ? Loc.T("Update.Notice.Updated", AppInfo.Name, version) : string.Empty;
        HasUpdatedPage = AppHost.CurrentReleasePage is not null;
        host.UpdateChanged += Apply;
        Apply(host.Update);
    }

    /// <summary>False when this build was made without a repository to update from.</summary>
    public bool IsSupported { get; }

    /// <summary>Installed by winget: new versions are installed with winget, never by the app.</summary>
    public bool IsWinget { get; }

    /// <summary>Whether the app may install versions on its own (it may not when winget installed it).</summary>
    public bool CanInstallAutomatically => IsSupported && !IsWinget;

    /// <summary>What to type to install the new version with winget.</summary>
    public string WingetCommand { get; }

    /// <summary>How a copy installed by winget gets its new versions.</summary>
    public string WingetDetailText => IsWinget ? Loc.T("Settings.Updates.Winget.Detail", AppInfo.Name, WingetCommand) : string.Empty;

    /// <summary>The window lends a way to copy text, as the app itself has no clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>Winget has the new version: the command to install it can be copied.</summary>
    [ObservableProperty]
    public partial bool CanCopyCommand { get; set; }

    /// <summary>The command was just copied, and the button says so for a moment.</summary>
    [ObservableProperty]
    public partial bool IsCommandCopied { get; set; }

    public string CurrentVersionText { get; } = Loc.T("Settings.Updates.Current", AppInfo.Version);

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>A newer version is out (whether or not it can be installed from here).</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; set; }

    [ObservableProperty]
    public partial string BadgeText { get; set; } = string.Empty;

    /// <summary>
    /// The notice of a newer version is up: it shows on every start until the version is
    /// installed, left for later (the rest of this run) or skipped (for good).
    /// </summary>
    [ObservableProperty]
    public partial bool IsNoticeVisible { get; set; }

    /// <summary>The small reminder in the top bar, once the notice was left for later.</summary>
    [ObservableProperty]
    public partial bool IsBadgeVisible { get; set; }

    /// <summary>The version found can be skipped or left for later: nothing is being done with it.</summary>
    [ObservableProperty]
    public partial bool CanDecide { get; set; }

    /// <summary>The app was updated since the person last looked, and says so.</summary>
    [ObservableProperty]
    public partial bool IsUpdatedNoticeVisible { get; set; }

    public string UpdatedText { get; }

    /// <summary>There is something to say about versions, and so a strip of the window to say it in.</summary>
    public bool HasNotice => IsNoticeVisible || IsUpdatedNoticeVisible;

    partial void OnIsNoticeVisibleChanged(bool value) => OnPropertyChanged(nameof(HasNotice));

    partial void OnIsUpdatedNoticeVisibleChanged(bool value) => OnPropertyChanged(nameof(HasNotice));

    public bool HasUpdatedPage { get; }

    [ObservableProperty]
    public partial bool CanInstall { get; set; }

    [ObservableProperty]
    public partial bool CanCheck { get; set; }

    [ObservableProperty]
    public partial bool IsDownloading { get; set; }

    /// <summary>Downloaded part, 0–100.</summary>
    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool HasPage { get; set; }

    [ObservableProperty]
    public partial bool CheckAutomatically { get; set; }

    [ObservableProperty]
    public partial bool InstallAutomatically { get; set; }

    partial void OnCheckAutomaticallyChanged(bool value)
    {
        if (!_loading)
        {
            _host.Settings.CheckForUpdates = value;
            _host.SaveSettings();
        }
    }

    partial void OnInstallAutomaticallyChanged(bool value)
    {
        if (!_loading)
        {
            _host.Settings.AutoInstallUpdates = value;
            _host.SaveSettings();
        }
    }

    private void Apply(UpdateView update)
    {
        _pageUrl = update.PageUrl;
        HasPage = update.PageUrl is not null;
        IsAvailable = update.Phase is UpdatePhase.Available or UpdatePhase.Manual or UpdatePhase.Failed or UpdatePhase.Winget;
        CanInstall = update.Phase is UpdatePhase.Available or UpdatePhase.Failed;
        CanCopyCommand = update.Phase == UpdatePhase.Winget;
        CanDecide = IsAvailable && !update.IsSkipped;

        // While the version is on its way in, the notice stays to show how far along it is.
        var underway = update.Phase is UpdatePhase.Downloading or UpdatePhase.Installing or UpdatePhase.Restarting;
        IsNoticeVisible = !_host.UpdatePostponed && (CanDecide || underway);
        IsBadgeVisible = CanDecide && !IsNoticeVisible;
        CanCheck = IsSupported && update.Phase is not (UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing or UpdatePhase.Restarting);
        IsDownloading = update.Phase == UpdatePhase.Downloading;
        Progress = update.Progress * 100;
        BadgeText = update.Version is null ? string.Empty : Loc.T("Update.Badge", update.Version);
        StatusText = !IsSupported
            ? Loc.T("Update.Status.Disabled")
            : update.Phase switch
            {
                UpdatePhase.Checking => Loc.T("Update.Status.Checking"),
                UpdatePhase.UpToDate => Loc.T("Update.Status.UpToDate"),
                UpdatePhase.Available when update.IsSkipped => Loc.T("Update.Status.Skipped", update.Version),
                UpdatePhase.Available => Loc.T("Update.Status.Available", update.Version),
                UpdatePhase.Downloading => Loc.T("Update.Status.Downloading", update.Version, Format.Percent(update.Progress)),
                UpdatePhase.Installing => Loc.T("Update.Status.Installing", update.Version),
                UpdatePhase.Restarting => Loc.T("Update.Status.Restarting"),
                UpdatePhase.CheckFailed => Loc.T("Update.Status.CheckFailed"),
                UpdatePhase.Failed => Loc.T("Update.Status.Failed"),
                UpdatePhase.Manual => Loc.T("Update.Status.Manual", update.Version),
                UpdatePhase.Winget when update.IsSkipped => Loc.T("Update.Status.Winget.Skipped", update.Version, AppInfo.Name, WingetCommand),
                UpdatePhase.Winget => Loc.T("Update.Status.Winget", update.Version, AppInfo.Name, WingetCommand),
                UpdatePhase.WingetPending => Loc.T("Update.Status.WingetPending", update.Version, AppInfo.Name),
                _ => string.Empty,
            };
    }

    /// <summary>Copies the winget command, and says so on the button for a moment.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CopyCommandAsync()
    {
        if (CopyText is null || WingetCommand.Length == 0)
        {
            return;
        }

        await CopyText(WingetCommand);
        var copy = ++_copies;
        IsCommandCopied = true;
        await Task.Delay(CopiedFor);
        if (copy == _copies)
        {
            IsCommandCopied = false;
        }
    }

    [RelayCommand]
    private Task CheckAsync() => _host.CheckForUpdatesAsync(manual: true);

    [RelayCommand]
    private Task InstallAsync() => _host.InstallUpdateAsync();

    [RelayCommand]
    private void OpenPage() => _host.OpenUrl(_pageUrl);

    /// <summary>Not now: the notice goes away until the app is started again.</summary>
    [RelayCommand]
    private void Later()
    {
        _host.UpdatePostponed = true;
        Apply(_host.Update);
    }

    /// <summary>Not this version: no more notices of it; the next one is announced.</summary>
    [RelayCommand]
    private void Skip() => _host.SkipUpdate();

    [RelayCommand]
    private void OpenUpdatedPage()
    {
        _host.OpenUrl(AppHost.CurrentReleasePage);
        CloseUpdatedNotice();
    }

    [RelayCommand]
    private void CloseUpdatedNotice()
    {
        _host.AcknowledgeUpdate();
        IsUpdatedNoticeVisible = false;
    }

    public void Dispose() => _host.UpdateChanged -= Apply;
}
