using System.Text.Json.Serialization;

namespace Dropnaut.Core.Config;

public enum PriorityMode
{
    /// <summary>Only games on the priority list are watched, in that order.</summary>
    PriorityOnly = 0,

    /// <summary>Priority list first; then the rest, soonest-ending campaign first.</summary>
    EndingSoonest = 1,

    /// <summary>Priority list first; then the rest, campaign with the least time to spare first.</summary>
    LowAvailabilityFirst = 2,
}

/// <summary>How a claimed drop is announced.</summary>
public enum NotificationStyle
{
    /// <summary>The app's own toast, drawn above the taskbar clock.</summary>
    App = 0,

    /// <summary>A Windows notification, which also lands in the notification center.</summary>
    Windows = 1,
}

/// <summary>What the window's close button does.</summary>
public enum CloseAction
{
    /// <summary>Ask each time, until the user asks for the answer to be remembered.</summary>
    Ask = 0,

    /// <summary>Hide the window and keep running in the system tray.</summary>
    Tray = 1,

    /// <summary>Exit the app.</summary>
    Exit = 2,
}

/// <summary>User preferences. Stored as JSON in the data folder.</summary>
public sealed class AppSettings
{
    public List<string> Priority { get; set; } = [];

    public List<string> Exclude { get; set; } = [];

    /// <summary>
    /// On a fresh install the priority list is empty, so the default mode watches any linked
    /// campaign, starting with the one that ends soonest.
    /// </summary>
    public PriorityMode PriorityMode { get; set; } = PriorityMode.EndingSoonest;

    /// <summary>Watch campaigns whose reward is a badge or emote even when no account is linked.</summary>
    public bool IncludeBadgesAndEmotes { get; set; } = true;

    /// <summary>Confirm with Twitch that the channel really offers the campaign before watching it.</summary>
    public bool VerifyChannelDrops { get; set; } = true;

    public bool MinimizeToTray { get; set; } = true;

    /// <summary>What the close button does. A new installation asks.</summary>
    public CloseAction CloseAction { get; set; } = CloseAction.Ask;

    /// <summary>
    /// Read only from files of earlier versions, where closing the window was a switch that was
    /// on unless the user turned it off. See <see cref="Migrate"/>.
    /// </summary>
    public bool? CloseToTray { get; set; }

    public bool Notifications { get; set; } = true;

    public NotificationStyle NotificationStyle { get; set; } = NotificationStyle.App;

    /// <summary>Interface language (a code such as "en" or "es"). The log is always in English.</summary>
    public string Language { get; set; } = "en";

    /// <summary>Look for a newer version on start and once in a while after that.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Install a newer version as soon as it is found, instead of waiting to be asked.</summary>
    public bool AutoInstallUpdates { get; set; }

    /// <summary>
    /// Last version installed without asking. A release that does not actually change the version
    /// would otherwise be installed again on every start.
    /// </summary>
    public string? LastAutoUpdate { get; set; }

    /// <summary>
    /// Version the person chose to skip, as its release is tagged. It is not announced again nor
    /// installed without asking; installing it by hand from the settings stays possible.
    /// </summary>
    public string? SkippedUpdate { get; set; }

    /// <summary>
    /// Version the person has been told is the one running. A later one running means the app was
    /// updated since, which it says once the window is looked at.
    /// </summary>
    public string? SeenVersion { get; set; }

    /// <summary>Mirrors the "start with Windows" option. Off by default.</summary>
    public bool StartWithWindows { get; set; }

    /// <summary>
    /// When Windows starts the app at sign-in, it starts hidden in the tray. Opening the app by
    /// hand always shows the window, whatever this says.
    /// </summary>
    public bool StartHiddenWithWindows { get; set; } = true;

    /// <summary>Folder the session was imported from; used to re-import if the token expires.</summary>
    public string? ImportSource { get; set; }

    /// <summary>Set once the preferences of a previous installation have been imported.</summary>
    public bool PreferencesImported { get; set; }

    /// <summary>
    /// Allows importing an existing session automatically when starting without one of our own.
    /// Turned off on a manual sign-out, so the app does not sign back in by itself.
    /// </summary>
    public bool AutoImportSession { get; set; } = true;

    public double? WindowWidth { get; set; }

    public double? WindowHeight { get; set; }

    /// <summary>
    /// Carries over what a file written by an earlier version says. Only a deliberate choice is
    /// kept: the old switch was on by default, so "on" says nothing and the user is asked, while
    /// "off" was the user saying that closing the window should exit.
    /// </summary>
    public void Migrate()
    {
        if (CloseToTray is false && CloseAction == CloseAction.Ask)
        {
            CloseAction = CloseAction.Exit;
        }

        CloseToTray = null;
    }

    public AppSettings Clone() => new()
    {
        Priority = [.. Priority],
        Exclude = [.. Exclude],
        PriorityMode = PriorityMode,
        IncludeBadgesAndEmotes = IncludeBadgesAndEmotes,
        VerifyChannelDrops = VerifyChannelDrops,
        MinimizeToTray = MinimizeToTray,
        CloseAction = CloseAction,
        CloseToTray = CloseToTray,
        Notifications = Notifications,
        NotificationStyle = NotificationStyle,
        Language = Language,
        CheckForUpdates = CheckForUpdates,
        AutoInstallUpdates = AutoInstallUpdates,
        LastAutoUpdate = LastAutoUpdate,
        SkippedUpdate = SkippedUpdate,
        SeenVersion = SeenVersion,
        StartWithWindows = StartWithWindows,
        StartHiddenWithWindows = StartHiddenWithWindows,
        ImportSource = ImportSource,
        PreferencesImported = PreferencesImported,
        AutoImportSession = AutoImportSession,
        WindowWidth = WindowWidth,
        WindowHeight = WindowHeight,
    };
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
