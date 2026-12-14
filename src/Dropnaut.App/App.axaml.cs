using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Dropnaut.App.Controls;
using Dropnaut.App.Localization;
using Dropnaut.App.Services;
using Dropnaut.App.ViewModels;
using Dropnaut.App.Views;
using Dropnaut.Core;
using Dropnaut.Core.Config;
using Dropnaut.Core.Infra;

namespace Dropnaut.App;

public sealed partial class App : Application
{
    private AppHost? _host;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private NativeMenuItem? _showItem;
    private NativeMenuItem? _pauseItem;
    private NativeMenuItem? _exitItem;
    private ToastWindow? _toast;
    private ToastWindow? _signInHint;
    private DispatcherTimer? _clipboardWatch;
    private uint _clipboardSequence;
    private int _clipboardRetries;
    private DateTime _clipboardWatchEnd;
    private CloseDialog? _closeDialog;
    private WindowState _restoreState = WindowState.Normal;
    private DispatcherTimer? _trimTimer;
    private bool _exiting;

    /// <summary>Command-line options; set by <see cref="Program"/> before the app starts.</summary>
    internal static StartupOptions Options { get; set; } = StartupOptions.Parse([]);

    /// <summary>Single-instance lock, used to answer whoever tries to open the app a second time.</summary>
    internal static SingleInstance? Instance { get; set; }

    /// <summary>
    /// Arguments to start the app again with once this run has ended (after an update); null when
    /// no restart was asked for.
    /// </summary>
    internal static IReadOnlyList<string>? RestartArguments { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The app lives in the tray: closing the window does not end it.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.UIThread.UnhandledException += OnUnhandledUiException;

            _host = new AppHost(Options);

            // The language has to be in place before any view model produces a text.
            Loc.Initialize(_host.Settings.Language, _host.Paths.LanguageDirectory);
            AsyncImage.Loader = _host.Images;
            _viewModel = new MainViewModel(_host);
            _window = new MainWindow(_viewModel);
            RestoreWindowSize(_window, _host);
            Attach(_window, _viewModel);

            CreateTray(_viewModel);
            _host.NotificationRequested += OnNotificationRequested;
            _host.SessionChanged += OnSessionChanged;
            _host.LanguageChanged += OnLanguageChanged;
            _host.RestartRequested += OnRestartRequested;
            Instance?.OnActivationRequested(() => Dispatcher.UIThread.Post(ShowWindow));

            _host.Start();

            // Opened by the user, the app always shows its window. Only a start that asks for it
            // (Windows at sign-in, an update that restarts a hidden app) goes straight to the tray.
            if (!Options.Minimized)
            {
                desktop.MainWindow = _window;
                _viewModel.IsWindowVisible = true;
            }
            else
            {
                // Started in the tray: memory is released as soon as the initial load is over.
                ScheduleTrim(TimeSpan.FromSeconds(30));
            }

            // While it stays hidden, the clean-up is repeated every now and then.
            _trimTimer = new DispatcherTimer(TimeSpan.FromMinutes(10), DispatcherPriority.Background, (_, _) => TrimIfHidden());
            _trimTimer.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void Attach(MainWindow window, MainViewModel viewModel)
    {
        window.Closing += OnWindowClosing;
        window.PropertyChanged += OnWindowPropertyChanged;
        window.Activated += OnWindowActivated;
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    private void Detach(MainWindow window, MainViewModel viewModel)
    {
        window.Closing -= OnWindowClosing;
        window.PropertyChanged -= OnWindowPropertyChanged;
        window.Activated -= OnWindowActivated;
        viewModel.PropertyChanged -= OnViewModelChanged;
    }

    // ───────────────────────────── System tray ─────────────────────────────

    private void CreateTray(MainViewModel viewModel)
    {
        _showItem = new NativeMenuItem();
        _showItem.Click += (_, _) => ShowWindow();
        _pauseItem = new NativeMenuItem();
        _pauseItem.Click += (_, _) => _host?.TogglePause();
        _exitItem = new NativeMenuItem();
        _exitItem.Click += (_, _) => _ = ExitAsync();

        var menu = new NativeMenu();
        menu.Items.Add(_showItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_exitItem);

        var assembly = typeof(App).Assembly.GetName().Name;
        using var icon = AssetLoader.Open(new Uri($"avares://{assembly}/Assets/app.ico"));
        _tray = new TrayIcon
        {
            Icon = new WindowIcon(icon),
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowWindow();
        SetValue(TrayIcon.IconsProperty, new TrayIcons { _tray });
        RefreshTray(viewModel);
    }

    /// <summary>Brings every tray text in line with the view model (and with the language in use).</summary>
    private void RefreshTray(MainViewModel viewModel)
    {
        _showItem?.Header = Loc.T("Tray.Show", AppInfo.Name);
        _exitItem?.Header = Loc.T("Tray.Exit");
        if (_pauseItem is not null)
        {
            _pauseItem.Header = viewModel.PauseLabel;
            _pauseItem.IsEnabled = viewModel.IsSignedIn;
        }

        _tray?.ToolTipText = viewModel.TrayToolTip;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null || _exiting)
        {
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.TrayToolTip) && _tray is not null)
        {
            _tray.ToolTipText = _viewModel.TrayToolTip;
        }
        else if (e.PropertyName == nameof(MainViewModel.PauseLabel) && _pauseItem is not null)
        {
            _pauseItem.Header = _viewModel.PauseLabel;
        }
        else if (e.PropertyName == nameof(MainViewModel.IsSignedIn) && _pauseItem is not null)
        {
            _pauseItem.IsEnabled = _viewModel.IsSignedIn;
        }
    }

    // ───────────────────────────── Window ─────────────────────────────

    private static void RestoreWindowSize(MainWindow window, AppHost host)
    {
        if (host.Settings is { WindowWidth: { } width, WindowHeight: { } height }
            && width >= window.MinWidth && height >= window.MinHeight && width <= 8000 && height <= 8000)
        {
            window.Width = width;
            window.Height = height;
        }
    }

    private void SaveWindowSize()
    {
        if (_window is { WindowState: WindowState.Normal, IsVisible: true } window && _host is not null)
        {
            _host.Settings.WindowWidth = Math.Round(window.Bounds.Width);
            _host.Settings.WindowHeight = Math.Round(window.Bounds.Height);
            _host.SaveSettings();
        }
    }

    private void ShowWindow()
    {
        if (_window is null || _exiting)
        {
            return;
        }

        if (!_window.IsVisible)
        {
            _window.Show();
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = _restoreState;
        }

        _window.Activate();
        SyncVisibility();
    }

    private void HideWindow()
    {
        SaveWindowSize();
        _window?.Hide();
        SyncVisibility();
        ScheduleTrim(TimeSpan.FromSeconds(5));
    }

    /// <summary>Tells the view model whether anybody can see the window; hidden, it refreshes far less.</summary>
    private void SyncVisibility()
    {
        if (_viewModel is not null && _window is not null)
        {
            _viewModel.IsWindowVisible = _window.IsVisible && _window.WindowState != WindowState.Minimized;
        }
    }

    private void ScheduleTrim(TimeSpan delay) => DispatcherTimer.RunOnce(TrimIfHidden, delay);

    // Hidden in the tray is how the app spends nearly all of its time: it has to stay small there.
    private void TrimIfHidden()
    {
        if (_window is { IsVisible: false } && !_exiting)
        {
            MemoryTrimmer.TrimInBackground(_host?.Images);
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exiting || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
        {
            return;
        }

        e.Cancel = true;
        switch (_host?.Settings.CloseAction)
        {
            case CloseAction.Tray:
                HideWindow();
                break;
            case CloseAction.Exit:
                _ = ExitAsync();
                break;
            default:
                _ = AskHowToCloseAsync();
                break;
        }
    }

    /// <summary>
    /// The close button means "hide" to some people and "exit" to others, and getting it wrong
    /// either leaves an app running that was meant to stop or stops one that was meant to keep
    /// earning drops. So, until the user settles it, the app asks. The answer can be remembered,
    /// and changed later in Settings.
    /// </summary>
    private async Task AskHowToCloseAsync()
    {
        if (_window is not { IsVisible: true } window || _host is not { } host)
        {
            return;
        }

        if (_closeDialog is { } open)
        {
            open.Activate();
            return;
        }

        // Closed from the taskbar while minimized: the question needs its window on screen.
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = _restoreState;
        }

        var dialog = new CloseDialog();
        _closeDialog = dialog;
        try
        {
            await dialog.ShowDialog(window);
        }
        finally
        {
            _closeDialog = null;
        }

        if (_exiting || dialog.Choice is not { } choice)
        {
            return;
        }

        if (dialog.Remember)
        {
            host.Settings.CloseAction = choice;
            host.SaveSettings();
            _viewModel?.Settings.ReloadCloseAction();
            host.Log.Info(choice == CloseAction.Tray
                ? "Closing the window now keeps the app in the tray (it can be changed in Settings)."
                : "Closing the window now exits the app (it can be changed in Settings).");
        }

        if (choice == CloseAction.Exit)
        {
            await ExitAsync();
        }
        else
        {
            HideWindow();
        }
    }

    /// <summary>Back in front, after a visit to the browser to link an account, perhaps.</summary>
    private void OnWindowActivated(object? sender, EventArgs e) => _host?.OnWindowActivated();

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty || _window is null || _exiting)
        {
            return;
        }

        if (_window.WindowState != WindowState.Minimized)
        {
            _restoreState = _window.WindowState;
            SyncVisibility();
        }
        else if (_host?.Settings.MinimizeToTray == true)
        {
            Dispatcher.UIThread.Post(HideWindow);
        }
        else
        {
            SyncVisibility();
        }
    }

    // ───────────────────────────── Language ─────────────────────────────

    /// <summary>
    /// Texts are produced once, when a view is built, so a change of language builds the window
    /// and its view models again and puts the new window where the old one was.
    /// </summary>
    private void OnLanguageChanged()
    {
        if (_host is null || _window is null || _viewModel is null || _exiting)
        {
            return;
        }

        var oldWindow = _window;
        var oldViewModel = _viewModel;
        var wasVisible = oldWindow.IsVisible;
        var state = oldWindow.WindowState;
        var position = oldWindow.Position;
        var size = oldWindow.Bounds.Size;
        var page = oldViewModel.SelectedIndex;
        Detach(oldWindow, oldViewModel);

        var viewModel = new MainViewModel(_host);
        viewModel.Navigate(page);
        var window = new MainWindow(viewModel);
        if (wasVisible && state == WindowState.Normal)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = position;
            window.Width = size.Width;
            window.Height = size.Height;
        }
        else
        {
            RestoreWindowSize(window, _host);
        }

        Attach(window, viewModel);
        _viewModel = viewModel;
        _window = window;
        RefreshTray(viewModel);

        if (wasVisible)
        {
            if (state == WindowState.Maximized)
            {
                window.WindowState = WindowState.Maximized;
            }

            window.Show();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = window;
            }

            window.Activate();
        }

        SyncVisibility();
        oldWindow.Close();
        oldViewModel.Dispose();
    }

    // ───────────────────────────── Notifications ─────────────────────────────

    private void OnNotificationRequested(NotificationContent content)
    {
        if (_host is not { } host || _exiting)
        {
            return;
        }

        // A test is always shown: it is how the user sees what the chosen style looks like.
        if (!content.IsTest && !host.Settings.Notifications)
        {
            return;
        }

        if (content.OnlyWhenHidden && _viewModel is { IsWindowVisible: true })
        {
            return;
        }

        if (host.Settings.NotificationStyle == NotificationStyle.Windows)
        {
            _ = ShowWindowsNotificationAsync(host, content);
        }
        else
        {
            ShowToast(content);
        }
    }

    private async Task ShowWindowsNotificationAsync(AppHost host, NotificationContent content)
    {
        var image = await WindowsNotifications.PrepareImageAsync(host.Images, content.ImageUrl, host.Paths.DataDirectory);
        if (_exiting)
        {
            return;
        }

        string[] lines = content.IsTest
            ? [content.Title, content.Detail]
            : [content.Heading ?? Loc.T("Toast.Claimed.Title"), content.Title, content.Detail];
        if (!WindowsNotifications.TryShow(lines, image, out var error))
        {
            host.Log.Warn("Windows did not take the notification; showing the app's own instead.", error);
            ShowToast(content);
        }
    }

    private void ShowToast(NotificationContent content)
    {
        _toast?.Close();
        var heading = content.Heading?.ToUpperInvariant() ?? Loc.T("Toast.Claimed");
        var toast = new ToastWindow(heading, content.Title, content.Detail, content.ImageUrl);
        toast.Clicked += ShowWindow;
        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_toast, toast))
            {
                _toast = null;
            }
        };
        _toast = toast;
        toast.Show();
    }

    // ───────────────────────────── Sign-in in the person's own browser ─────────────────────────────

    private static readonly TimeSpan ClipboardWatchInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ClipboardWatchLimit = TimeSpan.FromMinutes(15);
    private const int ClipboardReadRetries = 3;

    /// <summary>
    /// While the app waits for the address a sign-in in the person's browser ends on, it cannot
    /// see that browser and they are not looking at the app. So it says what to do where they are
    /// looking, in a hint over the browser, and notices by itself when they copy the address.
    /// </summary>
    private void OnSessionChanged(SessionView session)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSessionChanged(session));
            return;
        }

        if (session.Phase == SessionPhase.AwaitingAddress && !_exiting)
        {
            ShowSignInHint();
            StartClipboardWatch();
        }
        else
        {
            _signInHint?.Close();
            _clipboardWatch?.Stop();
        }
    }

    private void ShowSignInHint()
    {
        if (_signInHint is not null)
        {
            return;
        }

        var hint = ToastWindow.Hint(Loc.T("Hint.SignIn"), Loc.T("Hint.SignIn.Title"), Loc.T("Hint.SignIn.Detail"));
        hint.Clicked += ShowWindow;
        hint.Closed += (_, _) =>
        {
            if (ReferenceEquals(_signInHint, hint))
            {
                _signInHint = null;
            }
        };
        _signInHint = hint;
        hint.Show();
    }

    private void StartClipboardWatch()
    {
        if (_clipboardWatch is { IsEnabled: true })
        {
            return;
        }

        // What is on the clipboard already was not copied for this: only what comes next counts.
        _clipboardSequence = ClipboardSequence.Current;
        _clipboardRetries = 0;
        _clipboardWatchEnd = DateTime.UtcNow + ClipboardWatchLimit;
        _clipboardWatch ??= new DispatcherTimer(ClipboardWatchInterval, DispatcherPriority.Background, OnClipboardWatchTick);
        _clipboardWatch.Start();
    }

    private async void OnClipboardWatchTick(object? sender, EventArgs e)
    {
        if (_exiting || DateTime.UtcNow > _clipboardWatchEnd || _viewModel is not { } viewModel)
        {
            // After a long wait it is left to the person: coming back to the app, or its button.
            _clipboardWatch?.Stop();
            return;
        }

        var sequence = ClipboardSequence.Current;
        if (sequence == _clipboardSequence)
        {
            return;
        }

        switch (await viewModel.Login.TakeCopiedAddressAsync())
        {
            case ClipboardLook.Taken:
                _clipboardSequence = sequence;
                ShowWindow();
                break;

            case ClipboardLook.Unreadable when _clipboardRetries < ClipboardReadRetries:
                // Whoever copied may still be holding the clipboard: look again in a moment.
                _clipboardRetries++;
                break;

            default:
                _clipboardSequence = sequence;
                _clipboardRetries = 0;
                break;
        }
    }

    // ───────────────────────────── Exit, restart and errors ─────────────────────────────

    /// <summary>A new version has been put in place: close down and let <see cref="Program"/> start it.</summary>
    private void OnRestartRequested()
    {
        if (_exiting)
        {
            return;
        }

        var arguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(Options.DataDirectory))
        {
            arguments.Add(StartupOptions.DataDirectoryFlag);
            arguments.Add(Options.DataDirectory);
        }

        // An update that arrives while the app sits in the tray must not pop the window up.
        if (_window is not { IsVisible: true })
        {
            arguments.Add(StartupOptions.MinimizedFlag);
        }

        RestartArguments = arguments;
        _ = ExitAsync();
    }

    /// <summary>Orderly exit: stops watching, saves the settings and ends the process.</summary>
    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        SaveWindowSize();
        _exiting = true;
        _trimTimer?.Stop();
        _clipboardWatch?.Stop();
        _toast?.Close();
        _signInHint?.Close();
        _closeDialog?.Close();
        _window?.Hide();
        if (_tray is not null)
        {
            _tray.IsVisible = false;
        }

        if (_host is not null)
        {
            await _host.ShutdownAsync()
                .WaitAsync(TimeSpan.FromSeconds(10))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        _viewModel?.Dispose();
        _tray?.Dispose();
        (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    // A failure in an interface handler must not stop the watching: it is logged and life goes on.
    private void OnUnhandledUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.Write(e.Exception);
        if (!_exiting)
        {
            _host?.Log.Error("Unexpected error in the interface.", e.Exception);
        }

        e.Handled = true;
    }
}
