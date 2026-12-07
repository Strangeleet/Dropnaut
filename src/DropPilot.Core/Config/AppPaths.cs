namespace DropPilot.Core.Config;

/// <summary>The app's on-disk locations, all under a single data folder.</summary>
public sealed class AppPaths
{
    public AppPaths(string? dataDirectory = null)
    {
        DataDirectory = Path.GetFullPath(dataDirectory ?? DefaultDataDirectory);
    }

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name);

    public string DataDirectory { get; }

    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    /// <summary>Session encrypted with DPAPI (user scope).</summary>
    public string SessionFile => Path.Combine(DataDirectory, "session.bin");

    public string ImageCacheDirectory => Path.Combine(DataDirectory, "cache", "images");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Box art of the games seen so far, by name.</summary>
    public string GameCatalogFile => Path.Combine(DataDirectory, "cache", "games.json");

    /// <summary>Rewards earned and the campaigns that ended, kept after Twitch stops listing them.</summary>
    public string HistoryFile => Path.Combine(DataDirectory, "history.json");

    /// <summary>Scratch folder for a downloaded update.</summary>
    public string UpdateDirectory => Path.Combine(DataDirectory, "update");

    /// <summary>Extra interface languages dropped in by the user (one JSON file each).</summary>
    public string LanguageDirectory => Path.Combine(DataDirectory, "lang");

    public string LoginProfileDirectory => Path.Combine(DataDirectory, "login-profile");

    public void EnsureCreated() => Directory.CreateDirectory(DataDirectory);
}
