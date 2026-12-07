using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DropPilot.App.Localization;
using DropPilot.App.Services;
using DropPilot.Core;

namespace DropPilot.App.ViewModels;

/// <summary>Update state for the window's top bar and the Settings page.</summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly AppHost _host;
    private bool _loading = true;
    private string? _pageUrl;

    public UpdateViewModel(AppHost host)
    {
        _host = host;
        IsSupported = host.CanUpdate;
        CheckAutomatically = host.Settings.CheckForUpdates;
        InstallAutomatically = host.Settings.AutoInstallUpdates;
        _loading = false;
        host.UpdateChanged += Apply;
        Apply(host.Update);
    }

    /// <summary>False when this build was made without a repository to update from.</summary>
    public bool IsSupported { get; }

    public string CurrentVersionText { get; } = Loc.T("Settings.Updates.Current", AppInfo.Version);

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>A newer version is out (whether or not it can be installed from here).</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; set; }

    [ObservableProperty]
    public partial string BadgeText { get; set; } = string.Empty;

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
        IsAvailable = update.Phase is UpdatePhase.Available or UpdatePhase.Manual or UpdatePhase.Failed;
        CanInstall = update.Phase is UpdatePhase.Available or UpdatePhase.Failed;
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
                UpdatePhase.Available => Loc.T("Update.Status.Available", update.Version),
                UpdatePhase.Downloading => Loc.T("Update.Status.Downloading", update.Version, Format.Percent(update.Progress)),
                UpdatePhase.Installing => Loc.T("Update.Status.Installing", update.Version),
                UpdatePhase.Restarting => Loc.T("Update.Status.Restarting"),
                UpdatePhase.CheckFailed => Loc.T("Update.Status.CheckFailed"),
                UpdatePhase.Failed => Loc.T("Update.Status.Failed"),
                UpdatePhase.Manual => Loc.T("Update.Status.Manual", update.Version),
                _ => string.Empty,
            };
    }

    [RelayCommand]
    private Task CheckAsync() => _host.CheckForUpdatesAsync(manual: true);

    [RelayCommand]
    private Task InstallAsync() => _host.InstallUpdateAsync();

    [RelayCommand]
    private void OpenPage() => _host.OpenUrl(_pageUrl);

    public void Dispose() => _host.UpdateChanged -= Apply;
}
