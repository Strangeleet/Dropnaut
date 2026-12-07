using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;

namespace Dropnaut.App.ViewModels;

/// <summary>Screen shown while there is no valid session.</summary>
public sealed partial class LoginViewModel : ObservableObject, IDisposable
{
    private readonly AppHost _host;
    private string? _codePage;
    private int _copies;

    public LoginViewModel(AppHost host)
    {
        _host = host;
        host.SessionChanged += Apply;
        Apply(host.Session);
    }

    /// <summary>Opens the file picker to choose a session to import; assigned by the window.</summary>
    public Func<Task<string?>>? PickSessionFile { get; set; }

    /// <summary>Puts a text on the clipboard and tells whether it got there; assigned by the window.</summary>
    public Func<string, Task<bool>>? CopyText { get; set; }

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

    /// <summary>While signing in with a code: the code to look for on the Twitch page.</summary>
    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCode { get; set; }

    /// <summary>The code has just been copied: the button says so for a moment.</summary>
    [ObservableProperty]
    public partial bool CodeCopied { get; set; }

    private void Apply(SessionView session)
    {
        IsVisible = session.Phase != SessionPhase.SignedIn;
        IsBusy = session.Phase is SessionPhase.Starting or SessionPhase.SigningIn;
        CanSignIn = session.Phase == SessionPhase.NeedsLogin;
        CanCancel = session.Phase == SessionPhase.SigningIn;
        CanRetry = session.Phase == SessionPhase.Offline;
        _codePage = session.CodePage;
        Code = session.Code ?? string.Empty;
        HasCode = session is { Phase: SessionPhase.SigningIn, Code.Length: > 0 };
        CodeCopied = false;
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
    private Task SignInAsync() => _host.LoginWithCodeAsync();

    [RelayCommand]
    private Task SignInWithWindowAsync() => _host.LoginWithBrowserAsync();

    [RelayCommand]
    private async Task CopyCodeAsync()
    {
        if (CopyText is null || Code.Length == 0)
        {
            return;
        }

        // Says "copied" only when it is true: the code can still be read and selected by hand.
        if (!await CopyText(Code))
        {
            return;
        }

        var copy = ++_copies;
        CodeCopied = true;
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (copy == _copies)
        {
            CodeCopied = false;
        }
    }

    [RelayCommand]
    private void OpenCodePage() => _host.OpenUrl(_codePage);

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
