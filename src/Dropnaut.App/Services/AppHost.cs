using System.Diagnostics;
using Avalonia.Threading;
using Dropnaut.App.Localization;
using Dropnaut.Core;
using Dropnaut.Core.Auth;
using Dropnaut.Core.Config;
using Dropnaut.Core.Engine;
using Dropnaut.Core.History;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Model;
using Dropnaut.Core.Twitch;
using Dropnaut.Core.Update;

namespace Dropnaut.App.Services;

public enum SessionPhase
{
    Starting,
    SignedIn,
    NeedsLogin,
    Offline,

    /// <summary>The app's own browser window is open and being followed.</summary>
    SigningIn,

    /// <summary>A tab was opened in the person's browser; the app waits to be given the address it ends on.</summary>
    AwaitingAddress,
}

/// <summary>
/// Session state as the interface shows it. The message is kept as a translation key so it can be
/// shown again in another language.
/// </summary>
public sealed record SessionView(SessionPhase Phase, string? Login = null, string? MessageKey = null, object? MessageArgument = null)
{
    public string? Message => MessageKey is null ? null : Loc.T(MessageKey, MessageArgument);
}

public enum UpdatePhase
{
    /// <summary>Nothing looked up yet.</summary>
    Idle,
    Checking,
    UpToDate,

    /// <summary>A newer version is published and can be installed.</summary>
    Available,
    Downloading,
    Installing,
    Restarting,

    /// <summary>GitHub could not be asked.</summary>
    CheckFailed,

    /// <summary>Downloading or installing failed.</summary>
    Failed,

    /// <summary>A newer version exists but has to be fetched by hand (no package, or the folder is read-only).</summary>
    Manual,

    /// <summary>Installed by winget, which has a newer version: it is installed with winget.</summary>
    Winget,

    /// <summary>Installed by winget, and a newer version is out that winget does not have yet.</summary>
    WingetPending,
}

/// <summary>Where the app stands regarding updates.</summary>
/// <param name="Progress">Downloaded part, 0–1, while downloading.</param>
/// <param name="IsSkipped">The person chose to skip this version: it is there to install, but not announced.</param>
public sealed record UpdateView(UpdatePhase Phase, string? Version = null, double Progress = 0, string? PageUrl = null, bool IsSkipped = false);

/// <summary>What a notification shows.</summary>
/// <param name="Heading">What the notification is about; a claimed drop when left out.</param>
/// <param name="OnlyWhenHidden">Not worth showing while the window is on screen, where the same is said.</param>
public sealed record NotificationContent(
    string Title,
    string Detail,
    string? ImageUrl,
    bool IsTest = false,
    string? Heading = null,
    bool OnlyWhenHidden = false);

/// <summary>
/// Root of the application: creates the services, manages the session and the life cycle of the
/// watch engine, and re-raises its events on the interface thread. All network work happens in
/// background tasks; this class only coordinates them.
/// </summary>
public sealed class AppHost
{
    private readonly StartupOptions _options;
    private readonly SettingsStore _settingsStore;
    private readonly SecretRedactor _redactor = new();
    private readonly TwitchHttp _http = new();
    private readonly SessionManager _sessions;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, int> _knownMinutes = new(StringComparer.Ordinal);
    private readonly HttpClient _updateClient;
    private readonly UpdateChecker _updates;
    private readonly UpdateInstaller _installer;
    private readonly WingetPackage? _winget;

    private readonly DemoWorld? _demo;

    private WatchEngine? _engine;
    private ITwitchApi? _api;
    private CancellationTokenSource? _engineCancellation;
    private Task? _engineTask;
    private CancellationTokenSource? _loginCancellation;
    private Task _saveChain = Task.CompletedTask;
    private ReleaseInfo? _release;
    private bool _updateBusy;
    private string? _announced;
    private int _historyBusy;
    private int _epoch;
    private bool _stopped;

    public AppHost(StartupOptions options)
    {
        _options = options;
        var ownFolder = string.IsNullOrWhiteSpace(options.DataDirectory);

        // After the app has been renamed, what it kept under its earlier name comes along.
        var adopted = ownFolder ? FormerName.AdoptDataDirectory() : null;
        if (options.Demo)
        {
            DemoWorld.ClearFolder(options.DataDirectory!);
        }

        Paths = new AppPaths(ownFolder ? null : Path.GetFullPath(options.DataDirectory!));
        Paths.EnsureCreated();
        _settingsStore = new SettingsStore(Paths.SettingsFile);
        Settings = _settingsStore.Load();
        if (options.Demo)
        {
            _demo = new DemoWorld(Paths.DataDirectory, options.DemoFile);
            _demo.DrawArt();
            _demo.Prepare(Settings);
        }

        Log = new ActivityLog(logDirectory: Paths.LogDirectory, redactor: _redactor);
        CrashLog.Redactor = _redactor;
        if (adopted is not null)
        {
            Log.Info($"Took over the data folder the app kept under its earlier name ({adopted}).");
        }

        Images = new ImageLoader(Paths.ImageCacheDirectory) { LocalSource = _demo is null ? null : _demo.FindArt };
        Games = new GameCatalog(Paths.GameCatalogFile, Log);
        Games.Changed += () => Dispatcher.UIThread.Post(() => GameArtChanged?.Invoke());
        History = new DropHistory(Paths.HistoryFile, Log);
        _sessions = new SessionManager(new SessionStore(Paths.SessionFile), new AuthApi(_http), Log, _redactor);
        Session = new SessionView(SessionPhase.Starting, MessageKey: "Session.Checking");

        // Updates use their own client: it never carries the Twitch session, only the app's name.
        _updateClient = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        _updateClient.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.Name}/{AppInfo.Version}");
        _updates = new UpdateChecker(_updateClient, AppInfo.Repository);
        _installer = new UpdateInstaller(_updateClient, AppContext.BaseDirectory, Paths.UpdateDirectory, AppInfo.Name + ".exe");
        _winget = _updates.IsConfigured
            ? WingetPackage.Find(AppContext.BaseDirectory, WingetPackage.IdentifierFor(AppInfo.Repository, AppInfo.Name))
            : null;
        if (_winget is not null)
        {
            Log.Debug($"Installed with winget as {_winget.Identifier}: new versions are installed with winget.");
        }

        // Before the window is built, which shows it. A demo has no version history to speak of.
        if (_demo is null)
        {
            NoteVersion();
        }
    }

    public AppPaths Paths { get; }

    /// <summary>
    /// Started with <c>--demo</c>: everything shown is made up, nothing is sent to Twitch and
    /// nothing is written outside the demo's own folder.
    /// </summary>
    public bool IsDemo => _demo is not null;

    public AppSettings Settings { get; }

    public ActivityLog Log { get; }

    public ImageLoader Images { get; }

    /// <summary>Box art of games by name, including the ones with no campaign right now.</summary>
    public GameCatalog Games { get; }

    /// <summary>Rewards earned and ended campaigns, kept after Twitch stops listing them.</summary>
    public DropHistory History { get; }

    // Last known state, for views created after it happened.
    public SessionView Session { get; private set; }

    public EngineStatus Status { get; private set; } = new(EnginePhase.Starting);

    public InventorySnapshot? Inventory { get; private set; }

    public IReadOnlyList<Campaign> Plan { get; private set; } = [];

    public WatchState? Watching { get; private set; }

    public bool IsRealtimeConnected { get; private set; }

    public bool IsPaused { get; private set; }

    /// <summary>Drops claimed since the app started.</summary>
    public int ClaimedThisSession { get; private set; }

    /// <summary>Minutes of watch time Twitch has counted since the app started.</summary>
    public int MinutesThisSession { get; private set; }

    public UpdateView Update { get; private set; } = new(UpdatePhase.Idle);

    /// <summary>
    /// The version running, while the person has yet to be told the app was updated to it; null
    /// otherwise.
    /// </summary>
    public string? UpdatedTo { get; private set; }

    /// <summary>The person left the version found for later: no more notice of it in this run.</summary>
    public bool UpdatePostponed { get; set; }

    /// <summary>False when this build has no repository to update from.</summary>
    public bool CanUpdate => _updates.IsConfigured;

    /// <summary>
    /// The winget package this copy was installed as; null when it was not. Such a copy never
    /// replaces its own files: winget would refuse to upgrade or remove it afterwards.
    /// </summary>
    public WingetPackage? Winget => _winget;

    // Every one of these events is raised on the interface thread.
    public event Action<SessionView>? SessionChanged;

    public event Action<EngineStatus>? StatusChanged;

    public event Action<InventorySnapshot?>? InventoryChanged;

    public event Action<IReadOnlyList<Campaign>>? PlanChanged;

    public event Action<WatchState?>? WatchingChanged;

    public event Action<DropUpdate>? DropUpdated;

    public event Action<DropUpdate>? DropClaimed;

    public event Action<bool>? RealtimeChanged;

    /// <summary>The priority list, the exclusions or another preference changed.</summary>
    public event Action? PreferencesChanged;

    /// <summary>The counters of this run (claimed drops, watched minutes) changed.</summary>
    public event Action? StatsChanged;

    /// <summary>The box art of some game became known.</summary>
    public event Action? GameArtChanged;

    /// <summary>The history has something new: a reward, or a campaign that ended.</summary>
    public event Action? HistoryChanged;

    /// <summary>The interface language changed; every text on screen has to be produced again.</summary>
    public event Action? LanguageChanged;

    /// <summary>Something should be announced to the user (a claimed drop, or a test).</summary>
    public event Action<NotificationContent>? NotificationRequested;

    public event Action<UpdateView>? UpdateChanged;

    /// <summary>A new version is in place: the app has to close and start again.</summary>
    public event Action? RestartRequested;

    // ───────────────────────────── Session ─────────────────────────────

    /// <summary>Starts up: restores the session (or imports it) and gets the engine going.</summary>
    public void Start()
    {
        Log.Info($"{AppInfo.Name} {AppInfo.Version} started.");
        if (_demo is not null)
        {
            Log.Debug(_demo.IsFromFile
                ? "Demo: the campaigns come from a file, the account and its progress are made up, and only pictures are fetched."
                : "Demo: everything shown is made up and nothing is sent to Twitch.");
            if (_options.DemoFile is not null && !_demo.IsFromFile)
            {
                Log.Warn($"The demo could not use {_options.DemoFile}, so it shows its own campaigns.");
            }

            StartDemo();
            return;
        }

        RepairStartupEntry();
        RepairNotificationRegistration();
        _ = Task.Run(Images.PruneDisk);
        _ = Task.Run(_installer.CleanUp);
        _ = ConnectAsync();
        _ = RunUpdateLoopAsync();
    }

    /// <summary>
    /// With "Start with Windows" on, keeps that entry pointing at this copy of the app after its
    /// folder has moved or the app has been renamed. Development builds and runs on another data
    /// folder leave it alone.
    /// </summary>
    private void RepairStartupEntry()
    {
#if !DEBUG
        if (Settings.StartWithWindows && string.IsNullOrWhiteSpace(_options.DataDirectory) && StartupRegistration.Repair(Settings.StartHiddenWithWindows))
        {
            Log.Info("The Windows start-up entry now points to this copy of the app.");
        }
#endif
    }

    /// <summary>
    /// With Windows notifications picked, a renamed app tells Windows its new name. Development
    /// builds and runs on another data folder leave it alone.
    /// </summary>
    private void RepairNotificationRegistration()
    {
#if !DEBUG
        if (Settings.NotificationStyle == NotificationStyle.Windows && AppInfo.PreviousNames.Count > 0
            && string.IsNullOrWhiteSpace(_options.DataDirectory) && WindowsNotifications.CarryOver(Paths.DataDirectory))
        {
            Log.Info("Windows now knows the app by its current name for notifications.");
        }
#endif
    }

    private string? ResolveImportDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_options.ImportFrom))
        {
            return ExistingSessionImporter.FindSourceDirectory(_options.ImportFrom, AppContext.BaseDirectory, maxLevels: 0)
                   ?? Path.GetFullPath(_options.ImportFrom);
        }

        return Settings.AutoImportSession
            ? ExistingSessionImporter.FindSourceDirectory(Settings.ImportSource, AppContext.BaseDirectory)
            : null;
    }

    private async Task ConnectAsync()
    {
        var epoch = ++_epoch;
        SetSession(new SessionView(SessionPhase.Starting, MessageKey: "Session.Checking"));
        var backoff = new Backoff(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2));
        while (!_shutdown.IsCancellationRequested)
        {
            SessionResult result;
            string? importDirectory = null;
            try
            {
                result = await Task.Run(
                    async () =>
                    {
                        importDirectory = ResolveImportDirectory();
                        return await _sessions.RestoreAsync(importDirectory, _shutdown.Token).ConfigureAwait(false);
                    },
                    _shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                Log.Error("Could not check the session.", exception);
                result = new SessionResult(SessionOutcome.Offline, Problem: SessionProblem.Network, Detail: exception.Message);
            }

            if (epoch != _epoch)
            {
                return;
            }

            switch (result.Outcome)
            {
                case SessionOutcome.Ready:
                    if (result.Imported && importDirectory is not null)
                    {
                        Log.Success($"Existing session imported from {importDirectory}.");
                        Settings.ImportSource = importDirectory;
                    }

                    OnSessionReady(result.Session!, importDirectory);
                    return;

                case SessionOutcome.NeedsLogin:
                    SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: ProblemKey(result.Problem)));
                    return;

                default:
                    var delay = backoff.Next();
                    Log.Warn($"No connection to Twitch; trying again in {delay.TotalSeconds:0} s.", result.Detail);
                    SetSession(new SessionView(SessionPhase.Offline, MessageKey: "Session.Offline", MessageArgument: (int)delay.TotalSeconds));
                    try
                    {
                        await Task.Delay(delay, _shutdown.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    if (epoch != _epoch)
                    {
                        return;
                    }

                    break;
            }
        }
    }

    /// <summary>Text to show for a session problem; null leaves the sign-in screen's own wording.</summary>
    private static string? ProblemKey(SessionProblem problem) => problem switch
    {
        SessionProblem.FileUnusable => "Session.FileUnusable",
        SessionProblem.Rejected => "Session.Rejected",
        SessionProblem.WrongClient => "Session.WrongClient",
        SessionProblem.Network => "Session.ValidateOffline",
        _ => null,
    };

    /// <summary>Retries the connection right away (after the network comes back, for example).</summary>
    public void RetryConnection()
    {
        if (Session.Phase is SessionPhase.Offline or SessionPhase.NeedsLogin)
        {
            _ = ConnectAsync();
        }
    }

    /// <summary>Signs the made-up account in and gets the engine going on the made-up Twitch.</summary>
    private void StartDemo()
    {
        var demo = _demo!;
        ++_epoch;
        Log.Info($"Signed in as {DemoWorld.Login}.");
        SetSession(new SessionView(SessionPhase.SignedIn, DemoWorld.Login));
        StartEngine(DemoWorld.UserId, demo, demo, () => demo);
    }

    private void OnSessionReady(TwitchSession session, string? importDirectory)
    {
        _redactor.Register(session.AccessToken);
        ImportPreferencesOnce(importDirectory);
        Log.Info($"Signed in as {session.Login}.");
        SetSession(new SessionView(SessionPhase.SignedIn, session.Login));
        StartEngine(session);
    }

    private void ImportPreferencesOnce(string? importDirectory)
    {
        if (Settings.PreferencesImported)
        {
            return;
        }

        if (importDirectory is not null)
        {
            var file = Path.Combine(importDirectory, ExistingSessionImporter.SettingsFileName);
            if (ExistingSessionImporter.ReadPreferences(file) is { } imported)
            {
                ExistingSessionImporter.Apply(imported, Settings);
                Log.Success(
                    $"Preferences imported: {Settings.Priority.Count} prioritized games, {Settings.Exclude.Count} excluded.");
                Settings.PreferencesImported = true;
                PreferencesChanged?.Invoke();
            }
        }

        SaveSettings();
    }

    /// <summary>
    /// Opens Twitch's sign-in in a tab of the person's usual browser. Nothing is followed from
    /// here: the session arrives later through <see cref="SubmitSignInAddressAsync"/>.
    /// </summary>
    public void LoginInOwnBrowser()
    {
        if (_demo is not null)
        {
            StartDemo();
            return;
        }

        if (_loginCancellation is not null)
        {
            return;
        }

        ++_epoch;
        OpenSignInTab();
        SetSession(new SessionView(SessionPhase.AwaitingAddress, MessageKey: "Session.TabOpened"));
    }

    /// <summary>Opens the sign-in tab again, for whoever closed it or lost it.</summary>
    public void OpenSignInTab() => Launch(TabLogin.BuildStartUri(ClientProfile.AndroidApp).AbsoluteUri);

    /// <summary>
    /// Takes the address the sign-in in the person's browser ended on. False when the text is not
    /// that address: nothing changes then, unless <paramref name="explain"/> asks to say so.
    /// </summary>
    public async Task<bool> SubmitSignInAddressAsync(string? text, bool explain)
    {
        if (Session.Phase != SessionPhase.AwaitingAddress || _loginCancellation is not null)
        {
            return false;
        }

        var token = TabLogin.ExtractToken(text, ClientProfile.AndroidApp);
        if (token is null)
        {
            if (explain)
            {
                SetSession(new SessionView(SessionPhase.AwaitingAddress, MessageKey: "Session.AddressUnusable"));
            }

            return false;
        }

        _redactor.Register(token);
        var epoch = ++_epoch;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _loginCancellation = cancellation;
        SetSession(new SessionView(SessionPhase.Starting, MessageKey: "Session.Checking"));
        try
        {
            var accepted = await Task.Run(() => _sessions.AcceptTokenAsync(token, cancellation.Token), cancellation.Token);
            if (epoch != _epoch)
            {
                return false;
            }

            switch (accepted.Outcome)
            {
                case SessionOutcome.Ready:
                    Settings.AutoImportSession = true;
                    OnSessionReady(accepted.Session!, importDirectory: null);
                    return true;

                case SessionOutcome.Offline:
                    // The address is still good: it can be given again once Twitch answers.
                    SetSession(new SessionView(SessionPhase.AwaitingAddress, MessageKey: "Session.ValidateOffline"));
                    return false;

                default:
                    SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: ProblemKey(accepted.Problem) ?? "Session.Rejected"));
                    return false;
            }
        }
        catch (OperationCanceledException)
        {
            if (epoch == _epoch && !_shutdown.IsCancellationRequested)
            {
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.LoginCanceled"));
            }

            return false;
        }
        catch (Exception exception)
        {
            Log.Error("Sign-in failed.", exception);
            if (epoch == _epoch)
            {
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.LoginFailed"));
            }

            return false;
        }
        finally
        {
            _loginCancellation = null;
        }
    }

    /// <summary>Opens a browser window of the app's own to sign in to Twitch and waits for the outcome.</summary>
    public async Task LoginWithBrowserAsync()
    {
        if (_demo is not null)
        {
            StartDemo();
            return;
        }

        if (_loginCancellation is not null)
        {
            return;
        }

        var epoch = ++_epoch;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _loginCancellation = cancellation;
        SetSession(new SessionView(SessionPhase.SigningIn, MessageKey: "Session.BrowserOpened"));
        try
        {
            var login = await Task.Run(
                () => new BrowserLogin().RunAsync(ClientProfile.AndroidApp, Paths.LoginProfileDirectory, cancellation.Token),
                cancellation.Token);
            if (epoch != _epoch)
            {
                return;
            }

            switch (login.Status)
            {
                case BrowserLoginStatus.Success:
                    _redactor.Register(login.AccessToken);
                    var accepted = await Task.Run(() => _sessions.AcceptTokenAsync(login.AccessToken!, cancellation.Token), cancellation.Token);
                    if (epoch != _epoch)
                    {
                        return;
                    }

                    if (accepted.Outcome == SessionOutcome.Ready)
                    {
                        Settings.AutoImportSession = true;
                        OnSessionReady(accepted.Session!, importDirectory: null);
                    }
                    else
                    {
                        SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: ProblemKey(accepted.Problem) ?? "Session.Rejected"));
                    }

                    break;

                case BrowserLoginStatus.BrowserNotFound:
                    SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.BrowserNotFound"));
                    break;

                case BrowserLoginStatus.WindowClosed:
                    SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.WindowClosed"));
                    break;

                default:
                    Log.Warn("Browser sign-in failed.", login.Detail);
                    SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.LoginFailed"));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            if (epoch == _epoch && !_shutdown.IsCancellationRequested)
            {
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.LoginCanceled"));
            }
        }
        catch (Exception exception)
        {
            Log.Error("Sign-in failed.", exception);
            if (epoch == _epoch)
            {
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.LoginFailed"));
            }
        }
        finally
        {
            _loginCancellation = null;
        }
    }

    public void CancelLogin()
    {
        if (Session.Phase == SessionPhase.AwaitingAddress && _loginCancellation is null)
        {
            // Nothing is running while the app waits for the address: it only stops waiting.
            SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.LoginCanceled"));
            return;
        }

        try
        {
            _loginCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Imports the session from a cookie jar chosen by the user.</summary>
    public async Task ImportSessionAsync(string cookieJarPath)
    {
        if (_demo is not null)
        {
            StartDemo();
            return;
        }

        var epoch = ++_epoch;
        await StopEngineAsync();
        SetSession(new SessionView(SessionPhase.Starting, MessageKey: "Session.Importing"));
        SessionResult? result = null;
        try
        {
            result = await Task.Run(() => _sessions.ImportFromFileAsync(cookieJarPath, _shutdown.Token), _shutdown.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            Log.Error("Could not import the session.", exception);
        }

        if (epoch != _epoch)
        {
            return;
        }

        switch (result?.Outcome)
        {
            case SessionOutcome.Ready:
                var directory = Path.GetDirectoryName(Path.GetFullPath(cookieJarPath));
                Settings.ImportSource = directory;
                Settings.AutoImportSession = true;
                Log.Success("Session imported.");
                OnSessionReady(result.Session!, directory);
                break;
            case SessionOutcome.Offline:
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.ValidateOffline"));
                break;
            case null:
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.FileUnreadable"));
                break;
            default:
                SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: ProblemKey(result.Problem) ?? "Session.FileUnusable"));
                break;
        }
    }

    public async Task SignOutAsync()
    {
        ++_epoch;
        await StopEngineAsync();

        // The session is gone from this computer as soon as this call is made; what is awaited
        // further down is only Twitch's answer.
        var otherApp = ExistingSessionImporter.FindSourceDirectory(Settings.ImportSource, AppContext.BaseDirectory);
        var ending = _sessions.SignOutAsync(otherApp, _shutdown.Token);

        // Without this the next start would import the session again and sign back in by itself.
        Settings.AutoImportSession = false;
        SaveSettings();
        SetSession(new SessionView(SessionPhase.NeedsLogin, MessageKey: "Session.SignedOut"));

        SignOutOutcome outcome;
        try
        {
            outcome = await ending;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        switch (outcome)
        {
            case SignOutOutcome.Ended:
                Log.Info("Signed out. Twitch ended the session too: its token is no longer good for anything.");
                break;
            case SignOutOutcome.LeftForTheOtherApp:
                Log.Info("Signed out here. The session came from another app's file and was left open at Twitch for that app.");
                break;
            case SignOutOutcome.NotConfirmed:
                Log.Warn("Signed out here, but Twitch did not confirm ending the session: it stays open there until it expires.");
                break;
            default:
                Log.Info("Signed out.");
                break;
        }
    }

    private void SetSession(SessionView view)
    {
        Session = view;
        SessionChanged?.Invoke(view);
    }

    // ───────────────────────────── Engine ─────────────────────────────

    private void StartEngine(TwitchSession session)
    {
        var api = new TwitchApi(new GqlClient(_http, session), session);
        StartEngine(session.UserId, api, new PubSubClient(session, Log), () => new StreamWatcher(api, _http, session.UserAgent));
    }

    private void StartEngine(string userId, ITwitchApi api, IRealtimeFeed feed, Func<IStreamWatcher> watcher)
    {
        if (History.SetAccount(userId))
        {
            Log.Info("The history belonged to another account and was cleared.");
            HistoryChanged?.Invoke();
        }

        var engine = new WatchEngine(
            api,
            feed,
            watcher,
            userId,
            WatchPreferences.From(Settings),
            Log);

        // The engine reports from its own thread: each report is forwarded to the interface thread
        // and dropped if that engine has been replaced by then.
        void Forward(Action action) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_engine, engine))
            {
                action();
            }
        });

        engine.StatusChanged += status => Forward(() =>
        {
            Status = status;
            IsPaused = status.Phase == EnginePhase.Paused;
            StatusChanged?.Invoke(status);
        });
        engine.InventoryLoaded += snapshot => Forward(() =>
        {
            Inventory = snapshot;
            OnInventoryLoaded(snapshot);
            InventoryChanged?.Invoke(snapshot);
        });
        engine.PlanChanged += plan => Forward(() =>
        {
            Plan = plan;
            PlanChanged?.Invoke(plan);
        });
        engine.WatchingChanged += watch => Forward(() =>
        {
            Watching = watch;
            WatchingChanged?.Invoke(watch);
        });
        engine.DropUpdated += update => Forward(() =>
        {
            CountMinutes(update);
            History.Touch(update.Campaign);
            DropUpdated?.Invoke(update);
        });
        engine.DropClaimed += update => Forward(() =>
        {
            ClaimedThisSession++;
            History.MarkClaimed(update.Campaign, update.Drop);
            StatsChanged?.Invoke();
            DropClaimed?.Invoke(update);
            HistoryChanged?.Invoke();
            NotificationRequested?.Invoke(new NotificationContent(
                update.Drop.RewardText,
                $"{update.Campaign.Game.Name} · {update.Campaign.Name}",
                update.Drop.ImageUrl ?? update.Campaign.ImageUrl));
        });
        engine.RealtimeChanged += connected => Forward(() =>
        {
            IsRealtimeConnected = connected;
            RealtimeChanged?.Invoke(connected);
        });
        engine.SessionRejected += () => Forward(() => _ = HandleSessionRejectedAsync());

        _engine = engine;
        _api = api;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _engineCancellation = cancellation;
        _engineTask = Task.Run(() => engine.RunAsync(cancellation.Token));
    }

    private void OnInventoryLoaded(InventorySnapshot snapshot)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var campaign in snapshot.Campaigns)
        {
            if (CampaignRules.IsActive(campaign, now))
            {
                foreach (var drop in campaign.Drops)
                {
                    _knownMinutes.TryAdd(drop.Id, drop.CurrentMinutes);
                }
            }
        }

        ResolveGameArt(snapshot.Campaigns.Select(static campaign => campaign.Game).ToList());
        RefreshHistory(snapshot.Campaigns);
        NoteLinks(snapshot.Campaigns);
    }

    // ───────────────────────────── Linking an account ─────────────────────────────

    /// <summary>How long after opening a link page the app keeps looking for the link to show up.</summary>
    private static readonly TimeSpan LinkWatchLength = TimeSpan.FromMinutes(15);

    /// <summary>How often it looks while nobody comes back to the window.</summary>
    private static readonly TimeSpan LinkCheckInterval = TimeSpan.FromMinutes(2);

    /// <summary>Least time between two looks, however often the window comes to the front.</summary>
    private static readonly TimeSpan LinkCheckSpacing = TimeSpan.FromSeconds(20);

    private readonly Dictionary<string, DateTimeOffset> _linking = new(StringComparer.Ordinal);
    private HashSet<string>? _unlinked;
    private DispatcherTimer? _linkTimer;
    private DateTimeOffset _lastLinkCheck;

    /// <summary>
    /// Opens the page where the game account is linked, and looks for the link to show up: Twitch
    /// tells it only when the campaigns are loaded again, which would otherwise take up to half an
    /// hour. It looks when the window comes back to the front, and every couple of minutes.
    /// </summary>
    public void OpenLinkPage(Campaign campaign)
    {
        OpenUrl(campaign.LinkUrl);
        if (campaign.IsLinked || _demo is not null || _stopped)
        {
            return;
        }

        _linking[campaign.Id] = DateTimeOffset.UtcNow + LinkWatchLength;
        if (_linkTimer is null)
        {
            _linkTimer = new DispatcherTimer { Interval = LinkCheckInterval };
            _linkTimer.Tick += (_, _) => CheckLinks();
        }

        _linkTimer.Start();
    }

    /// <summary>The window came back to the front: someone who went to link an account may be done.</summary>
    public void OnWindowActivated() => CheckLinks();

    private void CheckLinks()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var id in _linking.Where(pair => pair.Value <= now).Select(static pair => pair.Key).ToList())
        {
            _linking.Remove(id);
        }

        if (_linking.Count == 0 || _stopped)
        {
            _linkTimer?.Stop();
            return;
        }

        if (now - _lastLinkCheck < LinkCheckSpacing)
        {
            return;
        }

        _lastLinkCheck = now;
        Send(EngineCommand.Reload);
    }

    /// <summary>
    /// Says when the account of a campaign that was listed as not linked turns out linked (here or
    /// anywhere else), and stops looking for that one.
    /// </summary>
    private void NoteLinks(IReadOnlyList<Campaign> campaigns)
    {
        var unlinked = campaigns.Where(static c => !c.IsLinked).Select(static c => c.Id).ToHashSet(StringComparer.Ordinal);
        var games = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var campaign in campaigns)
        {
            if (!campaign.IsLinked)
            {
                continue;
            }

            // Both are worked out before either is used: the first one also stops the looking.
            var awaited = _linking.Remove(campaign.Id);
            var wasUnlinked = _unlinked?.Contains(campaign.Id) == true;

            // One account covers every campaign of the game: it is said once.
            if ((awaited || wasUnlinked) && games.Add(campaign.Game.Name))
            {
                Log.Success($"Account linked for {campaign.Game.Name}: its drops can be earned now.");
            }
        }

        _unlinked = unlinked;
        if (_linking.Count == 0)
        {
            _linkTimer?.Stop();
        }
    }

    /// <summary>
    /// Brings the history up to date in the background: the campaigns just loaded, plus what
    /// Twitch still tells about the past (the rewards it awarded and the campaigns that ended in
    /// about the last day).
    /// </summary>
    private void RefreshHistory(IReadOnlyList<Campaign> campaigns)
    {
        if (_api is not { } api || _stopped || Interlocked.Exchange(ref _historyBusy, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var past = TwitchHistory.Empty;
                try
                {
                    past = await api.GetHistoryAsync(History.KnownIds(), _shutdown.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is GqlException or TwitchUnavailableException or TwitchAuthException)
                {
                    // The campaigns just loaded are still worth recording.
                    Log.Debug($"Could not read the past campaigns from Twitch: {exception.Message}");
                }

                if (History.Record(campaigns.Concat(past.EndedCampaigns), past.Rewards))
                {
                    Dispatcher.UIThread.Post(() => HistoryChanged?.Invoke());
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Interlocked.Exchange(ref _historyBusy, 0);
            }
        });
    }

    // Minutes earned in this run: only the active drop counts, because its siblings advance
    // alongside it and adding them up would double the figure.
    private void CountMinutes(DropUpdate update)
    {
        var previous = _knownMinutes.GetValueOrDefault(update.Drop.Id, -1);
        var current = update.Drop.CurrentMinutes;
        _knownMinutes[update.Drop.Id] = current;
        if (previous >= 0 && current > previous && Watching?.ActiveDrop?.Id == update.Drop.Id)
        {
            MinutesThisSession += current - previous;
            StatsChanged?.Invoke();
        }
    }

    /// <summary>
    /// Records the box art of the games just seen and asks, in the background, for the art of
    /// listed games that no campaign describes.
    /// </summary>
    private void ResolveGameArt(IReadOnlyList<Game>? seen = null)
    {
        if (_api is not { } api || _stopped)
        {
            return;
        }

        // The lists belong to the interface thread: they are copied here, before going off it.
        var names = Settings.Priority.Concat(Settings.Exclude).ToList();
        _ = Task.Run(async () =>
        {
            if (seen is not null && Games.Remember(seen))
            {
                Dispatcher.UIThread.Post(() => GameArtChanged?.Invoke());
            }

            await Games.ResolveAsync(api, names, _shutdown.Token).ConfigureAwait(false);
        });
    }

    private async Task HandleSessionRejectedAsync()
    {
        await StopEngineAsync();
        // The saved session is no longer good: try to import it again, otherwise ask to sign in.
        await ConnectAsync();
    }

    private async Task StopEngineAsync()
    {
        var task = _engineTask;
        var cancellation = _engineCancellation;
        _engine = null;
        _api = null;
        _engineTask = null;
        _engineCancellation = null;
        if (cancellation is not null)
        {
            await cancellation.CancelAsync();
            if (task is not null)
            {
                await task.WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }

            cancellation.Dispose();
        }

        if (_stopped)
        {
            return;
        }

        Inventory = null;
        Plan = [];
        Watching = null;
        IsRealtimeConnected = false;
        IsPaused = false;
        _knownMinutes.Clear();
        Status = new EngineStatus(EnginePhase.Stopped);
        WatchingChanged?.Invoke(null);
        PlanChanged?.Invoke(Plan);
        InventoryChanged?.Invoke(null);
        RealtimeChanged?.Invoke(false);
        StatusChanged?.Invoke(Status);
    }

    public void Send(EngineCommand command) => _engine?.Send(command);

    public void TogglePause() => Send(IsPaused ? EngineCommand.Resume : EngineCommand.Pause);

    /// <summary>
    /// Live channels where the campaign can be earned right now, best first. Asked on demand, when
    /// the user opens the channel list.
    /// </summary>
    public async Task<IReadOnlyList<LiveStream>> ListChannelsAsync(Campaign campaign)
    {
        if (_api is not { } api || _engine is not { } engine)
        {
            return [];
        }

        return await Task.Run(
            () => ChannelPicker.FindLiveAsync(api, campaign, engine.Options, _shutdown.Token),
            _shutdown.Token);
    }

    /// <summary>Watches the channel the user picked for that campaign.</summary>
    public void WatchChannel(Campaign campaign, LiveStream stream) => _engine?.WatchChannel(campaign, stream);

    // ───────────────────────────── Settings ─────────────────────────────

    /// <summary>Saves the settings in the background, in order.</summary>
    public void SaveSettings()
    {
        var snapshot = Settings.Clone();
        _saveChain = _saveChain.ContinueWith(
            _ =>
            {
                try
                {
                    _settingsStore.Save(snapshot);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log.Warn("Could not save the settings.", exception.Message);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    /// <summary>Saves a change to the priority list, the exclusions or the drop options and hands it to the engine.</summary>
    public void ApplyPreferences()
    {
        SaveSettings();
        _engine?.UpdatePreferences(WatchPreferences.From(Settings));
        PreferencesChanged?.Invoke();
        ResolveGameArt();
    }

    /// <summary>Switches the interface language and asks for the interface to be rebuilt.</summary>
    public void SetLanguage(string code)
    {
        if (string.Equals(Loc.Language, code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Loc.Use(code);
        Settings.Language = Loc.Language;
        SaveSettings();
        Log.Info($"Interface language set to {Loc.Language}.");
        LanguageChanged?.Invoke();
    }

    /// <summary>Shows a sample notification, so the user can see the chosen style.</summary>
    public void SendTestNotification() =>
        NotificationRequested?.Invoke(new NotificationContent(
            Loc.T("Toast.Test.Title"),
            Loc.T("Toast.Test.Detail"),
            Watching?.ActiveDrop?.ImageUrl ?? Watching?.Campaign.ImageUrl,
            IsTest: true));

    // ───────────────────────────── Updates ─────────────────────────────

    private async Task RunUpdateLoopAsync()
    {
        try
        {
            // Not at the very start: the session and the inventory come first.
            await Task.Delay(TimeSpan.FromSeconds(20), _shutdown.Token);
            while (!_shutdown.IsCancellationRequested)
            {
                if (Settings.CheckForUpdates)
                {
                    await CheckForUpdatesAsync(manual: false);
                }

                await Task.Delay(TimeSpan.FromHours(12), _shutdown.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Asks GitHub whether a newer version is published.</summary>
    /// <param name="manual">The user asked: failures are shown instead of being left for the next try.</param>
    public async Task CheckForUpdatesAsync(bool manual)
    {
        if (!CanUpdate || _updateBusy)
        {
            return;
        }

        _updateBusy = true;
        var previous = Update;
        if (manual)
        {
            SetUpdate(new UpdateView(UpdatePhase.Checking));
        }

        try
        {
            var release = await Task.Run(() => _updates.GetLatestAsync(_shutdown.Token), _shutdown.Token);
            if (release is null || !UpdateChecker.IsNewer(release, AppInfo.Version))
            {
                _release = null;
                SetUpdate(new UpdateView(UpdatePhase.UpToDate));
                return;
            }

            // A copy winget installed only hears of a version once winget has it: before that,
            // the upgrade command would find nothing.
            var phase = release.Asset is null ? UpdatePhase.Manual : UpdatePhase.Available;
            if (_winget is not null)
            {
                phase = await Task.Run(() => _winget.HasVersionAsync(_updateClient, release.VersionText, _shutdown.Token), _shutdown.Token)
                    ? UpdatePhase.Winget
                    : UpdatePhase.WingetPending;
            }

            if (_release?.Tag != release.Tag || (phase == UpdatePhase.Winget && previous.Phase != UpdatePhase.Winget))
            {
                Log.Info(phase == UpdatePhase.WingetPending
                    ? $"Version {release.VersionText} is out. Winget does not have it yet."
                    : $"Version {release.VersionText} is available.");
            }

            _release = release;
            SetUpdate(new UpdateView(
                phase,
                release.VersionText,
                PageUrl: release.PageUrl,
                IsSkipped: UpdateChecker.IsSkipped(release, Settings.SkippedUpdate)));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (HttpRequestException exception)
        {
            Log.Debug($"Could not check for updates: {exception.Message}");
            SetUpdate(manual ? new UpdateView(UpdatePhase.CheckFailed) : previous);
            return;
        }
        finally
        {
            _updateBusy = false;
        }

        if (Update.IsSkipped || Update.Phase == UpdatePhase.WingetPending)
        {
            return;
        }

        // Installing on its own only ever happens once per version: a release that failed to
        // change the version number must not put the app in a restart loop.
        if (Settings.AutoInstallUpdates && _winget is null && _release is { Asset: not null } found && Settings.LastAutoUpdate != found.Tag)
        {
            Settings.LastAutoUpdate = found.Tag;
            SaveSettings();
            await InstallUpdateAsync();
            return;
        }

        // The window says it; in the tray there is no window to say it in. Once per run is enough:
        // the next start asks again.
        if (!manual && _release is { } waiting && _announced != waiting.Tag)
        {
            _announced = waiting.Tag;
            NotificationRequested?.Invoke(new NotificationContent(
                Loc.T("Update.Status.Available", waiting.VersionText),
                Loc.T("Update.Toast.Detail", AppInfo.Name),
                ImageUrl: null,
                Heading: Loc.T("Update.Toast.Heading"),
                OnlyWhenHidden: true));
        }
    }

    /// <summary>
    /// Leaves the version found alone: no notice of it and no installing it without asking, now
    /// or on later starts. It can still be installed by hand, and the one after it is announced.
    /// </summary>
    public void SkipUpdate()
    {
        if (_release is not { } release || _updateBusy || Update.IsSkipped)
        {
            return;
        }

        Settings.SkippedUpdate = release.Tag;
        SaveSettings();
        Log.Info($"Version {release.VersionText} skipped: it will not be announced again.");
        SetUpdate(Update with { IsSkipped = true });
    }

    /// <summary>
    /// Works out whether the app was updated since the person last saw it running. A copy that has
    /// never kept track (its first run, or the first with this feature) only knows of an update
    /// when the app installed it by itself.
    /// </summary>
    private void NoteVersion()
    {
        var updated = Settings.SeenVersion is null
            ? UpdateChecker.IsSame(Settings.LastAutoUpdate, AppInfo.Version)
            : UpdateChecker.IsLater(AppInfo.Version, Settings.SeenVersion);
        if (updated)
        {
            UpdatedTo = AppInfo.Version;
        }
        else if (Settings.SeenVersion != AppInfo.Version)
        {
            Settings.SeenVersion = AppInfo.Version;
            SaveSettings();
        }

        // A version skipped and then installed by hand, or left behind, is no longer one to skip.
        if (Settings.SkippedUpdate is not null && !UpdateChecker.IsLater(Settings.SkippedUpdate, AppInfo.Version))
        {
            Settings.SkippedUpdate = null;
            SaveSettings();
        }
    }

    /// <summary>The person has been told the app was updated.</summary>
    public void AcknowledgeUpdate()
    {
        if (UpdatedTo is null)
        {
            return;
        }

        UpdatedTo = null;
        Settings.SeenVersion = AppInfo.Version;
        SaveSettings();
    }

    /// <summary>Page that tells what changed in the version running; null when there is nowhere to look.</summary>
    public static string? CurrentReleasePage => UpdateChecker.ReleasePage(AppInfo.Repository, AppInfo.Version);

    /// <summary>Downloads the version found, checks it, swaps the files and asks for a restart.</summary>
    public async Task InstallUpdateAsync()
    {
        if (_release is not { Asset: { } asset } release || _updateBusy || _winget is not null)
        {
            return;
        }

        if (!_installer.CanInstall())
        {
            SetUpdate(new UpdateView(UpdatePhase.Manual, release.VersionText, PageUrl: release.PageUrl));
            return;
        }

        _updateBusy = true;
        try
        {
            Log.Info($"Downloading version {release.VersionText}.");
            SetUpdate(new UpdateView(UpdatePhase.Downloading, release.VersionText, PageUrl: release.PageUrl));
            var shown = 0;
            var progress = new Progress<double>(fraction =>
            {
                // Reported on the interface thread; only whole percents are worth a refresh.
                var percent = (int)(fraction * 100);
                if (percent > shown && Update.Phase == UpdatePhase.Downloading)
                {
                    shown = percent;
                    SetUpdate(Update with { Progress = fraction });
                }
            });
            var package = await Task.Run(() => _installer.DownloadAsync(asset, progress, _shutdown.Token), _shutdown.Token);
            SetUpdate(new UpdateView(UpdatePhase.Installing, release.VersionText, PageUrl: release.PageUrl));
            await Task.Run(() => _installer.Apply(package), _shutdown.Token);
            Log.Success($"Version {release.VersionText} installed. Restarting.");
            SetUpdate(new UpdateView(UpdatePhase.Restarting, release.VersionText));
            RestartRequested?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is UpdateException or HttpRequestException or IOException)
        {
            Log.Warn($"Version {release.VersionText} could not be installed.", exception.Message);
            SetUpdate(new UpdateView(UpdatePhase.Failed, release.VersionText, PageUrl: release.PageUrl));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    private void SetUpdate(UpdateView view)
    {
        Update = view;
        UpdateChanged?.Invoke(view);
    }

    // ───────────────────────────── Utilities ─────────────────────────────

    /// <summary>Opens a web address in the default browser (http/https only).</summary>
    public void OpenUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            Launch(uri.AbsoluteUri);
        }
    }

    public void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Launch(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Could not open the folder.", exception.Message);
        }
    }

    private void Launch(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Warn("Could not open the requested item.", exception.Message);
        }
    }

    /// <summary>Stops everything in an orderly way before exiting.</summary>
    public async Task ShutdownAsync()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        ++_epoch;
        Log.Info("Shutting down…");
        await _shutdown.CancelAsync();
        await StopEngineAsync();
        await _saveChain.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        History.Flush();
        await Log.DisposeAsync();
        Images.Dispose();
        _http.Dispose();
        _updateClient.Dispose();
    }
}
