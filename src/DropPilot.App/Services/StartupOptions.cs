namespace DropPilot.App.Services;

/// <summary>Command-line options.</summary>
/// <param name="Minimized">
/// Start hidden in the system tray. Only whoever starts the app can ask for it (Windows at
/// sign-in, an update restarting a hidden app): opened by hand, the app always shows its window.
/// </param>
/// <param name="DataDirectory">Alternate data folder (settings, encrypted session, cache, logs).</param>
/// <param name="ImportFrom">Folder to import an existing session from (<c>cookies.jar</c>).</param>
public sealed record StartupOptions(bool Minimized, string? DataDirectory, string? ImportFrom)
{
    public const string MinimizedFlag = "--minimized";
    public const string DataDirectoryFlag = "--data-dir";
    public const string ImportFromFlag = "--import-from";

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var minimized = false;
        string? dataDirectory = null;
        string? importFrom = null;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Equals(MinimizedFlag, StringComparison.OrdinalIgnoreCase))
            {
                minimized = true;
            }
            else if (arg.Equals(DataDirectoryFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                dataDirectory = args[++i];
            }
            else if (arg.Equals(ImportFromFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                importFrom = args[++i];
            }
        }

        return new StartupOptions(minimized, dataDirectory, importFrom);
    }
}
