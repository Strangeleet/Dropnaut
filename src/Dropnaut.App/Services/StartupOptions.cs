using Dropnaut.Core;

namespace Dropnaut.App.Services;

/// <summary>Command-line options.</summary>
/// <param name="Minimized">
/// Start hidden in the system tray. Only whoever starts the app can ask for it (Windows at
/// sign-in, an update restarting a hidden app): opened by hand, the app always shows its window.
/// </param>
/// <param name="DataDirectory">Alternate data folder (settings, encrypted session, cache, logs).</param>
/// <param name="ImportFrom">Folder to import an existing session from (<c>cookies.jar</c>).</param>
/// <param name="Demo">Show the app working with made-up data, without an account.</param>
/// <param name="DemoFile">A file with the campaigns the demo shows instead of its invented ones.</param>
public sealed record StartupOptions(bool Minimized, string? DataDirectory, string? ImportFrom, bool Demo = false, string? DemoFile = null)
{
    public const string MinimizedFlag = "--minimized";
    public const string DataDirectoryFlag = "--data-dir";
    public const string ImportFromFlag = "--import-from";
    public const string DemoFlag = "--demo";

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var minimized = false;
        string? dataDirectory = null;
        string? importFrom = null;
        var demo = false;
        string? demoFile = null;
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
            else if (arg.Equals(DemoFlag, StringComparison.OrdinalIgnoreCase))
            {
                demo = true;
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    demoFile = args[++i];
                }
            }
        }

        // The demo keeps to a folder of its own, away from the real data, whatever else was asked.
        return demo
            ? new StartupOptions(minimized, Path.Combine(Path.GetTempPath(), AppInfo.Name + "-demo"), ImportFrom: null, Demo: true, demoFile)
            : new StartupOptions(minimized, dataDirectory, importFrom);
    }
}
