using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;

namespace Dropnaut.App.ViewModels;

/// <summary>What a look at the clipboard found while the app waits for a sign-in address.</summary>
public enum ClipboardLook
{
    /// <summary>The address was there and the session it carries was accepted.</summary>
    Taken,

    /// <summary>Something else was there, or the address did not lead to a session.</summary>
    Nothing,

    /// <summary>There was no text to read, or Windows would not give it right now.</summary>
    Unreadable,
}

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

    /// <summary>Reads the text on the clipboard, if any; assigned by the window.</summary>
    public Func<Task<string?>>? ReadClipboardText { get; set; }

    /// <summary>Empties the clipboard if it still holds the given text; assigned by the window.</summary>
    public Func<string, Task>? ForgetClipboardText { get; set; }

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

    /// <summary>The sign-in went to the person's own browser and the app waits for the address it ends on.</summary>
    [ObservableProperty]
    public partial bool AwaitsAddress { get; set; }

    private void Apply(SessionView session)
    {
        IsVisible = session.Phase != SessionPhase.SignedIn;
        IsBusy = session.Phase is SessionPhase.Starting or SessionPhase.SigningIn or SessionPhase.AwaitingAddress;
        CanSignIn = session.Phase == SessionPhase.NeedsLogin;
        CanCancel = session.Phase is SessionPhase.SigningIn or SessionPhase.AwaitingAddress;
        CanRetry = session.Phase == SessionPhase.Offline;
        AwaitsAddress = session.Phase == SessionPhase.AwaitingAddress;
        Title = session.Phase switch
        {
            SessionPhase.Starting => Loc.T("Login.Connecting.Title"),
            SessionPhase.SigningIn => Loc.T("Login.SigningIn.Title"),
            SessionPhase.AwaitingAddress => Loc.T("Login.AwaitingAddress.Title"),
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
    private void SignIn() => _host.LoginInOwnBrowser();

    [RelayCommand]
    private Task SignInWithWindowAsync() => _host.LoginWithBrowserAsync();

    [RelayCommand]
    private void OpenTabAgain() => _host.OpenSignInTab();

    [RelayCommand]
    private Task PasteAddressAsync() => TakeAddressFromClipboardAsync(explain: true);

    /// <summary>
    /// Looks at the clipboard for the address the person was asked to copy: when they come back
    /// to the app and whenever something new is copied while it waits. The address is taken
    /// without another click; anything else is left alone and nothing is said about it.
    /// </summary>
    public Task<ClipboardLook> TakeCopiedAddressAsync() =>
        AwaitsAddress ? TakeAddressFromClipboardAsync(explain: false) : Task.FromResult(ClipboardLook.Nothing);

    private async Task<ClipboardLook> TakeAddressFromClipboardAsync(bool explain)
    {
        if (ReadClipboardText is null)
        {
            return ClipboardLook.Unreadable;
        }

        var text = await ReadClipboardText();
        if (!await _host.SubmitSignInAddressAsync(text, explain))
        {
            return text is null ? ClipboardLook.Unreadable : ClipboardLook.Nothing;
        }

        if (text is not null && ForgetClipboardText is not null)
        {
            // The address is a key to the account: it has done its job and should not linger.
            await ForgetClipboardText(text);
        }

        return ClipboardLook.Taken;
    }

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
