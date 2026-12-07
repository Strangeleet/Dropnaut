using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DropPilot.App.Localization;
using DropPilot.App.Services;

namespace DropPilot.App.ViewModels;

/// <summary>Screen shown while there is no valid session.</summary>
public sealed partial class LoginViewModel : ObservableObject, IDisposable
{
    private readonly AppHost _host;

    public LoginViewModel(AppHost host)
    {
        _host = host;
        host.SessionChanged += Apply;
        Apply(host.Session);
    }

    /// <summary>Opens the file picker to choose a session to import; assigned by the window.</summary>
    public Func<Task<string?>>? PickSessionFile { get; set; }

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool CanSignIn { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    public partial bool CanRetry { get; set; }

    private void Apply(SessionView session)
    {
        IsVisible = session.Phase != SessionPhase.SignedIn;
        IsBusy = session.Phase is SessionPhase.Starting or SessionPhase.SigningIn;
        CanSignIn = session.Phase == SessionPhase.NeedsLogin;
        CanCancel = session.Phase == SessionPhase.SigningIn;
        CanRetry = session.Phase == SessionPhase.Offline;
        Title = session.Phase switch
        {
            SessionPhase.Starting => Loc.T("Login.Connecting.Title"),
            SessionPhase.SigningIn => Loc.T("Login.SigningIn.Title"),
            SessionPhase.Offline => Loc.T("Login.Offline.Title"),
            SessionPhase.NeedsLogin => Loc.T("Login.NeedsLogin.Title"),
            _ => string.Empty,
        };
        Message = session.Message ?? session.Phase switch
        {
            SessionPhase.NeedsLogin => Loc.T("Login.NeedsLogin.Message"),
            _ => string.Empty,
        };
    }

    [RelayCommand]
    private Task SignInAsync() => _host.LoginWithBrowserAsync();

    [RelayCommand]
    private void Cancel() => _host.CancelLogin();

    [RelayCommand]
    private void Retry() => _host.RetryConnection();

    [RelayCommand]
    private async Task ImportAsync()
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

    public void Dispose() => _host.SessionChanged -= Apply;
}
