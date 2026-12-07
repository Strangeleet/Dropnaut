using Dropnaut.Core;
using Dropnaut.Core.Config;
using Microsoft.Win32;

namespace Dropnaut.App.Services;

/// <summary>
/// Launch at Windows startup through the current user's "Run" key (no administrator rights
/// required). The entry is only created or removed when the user changes the option in Settings;
/// once it exists, it is kept pointing at the app if the app's folder moves or the app is renamed.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Enables or disables launch at startup. Returns false if the change could not be applied.</summary>
    /// <param name="enabled">Whether Windows should start the app at sign-in.</param>
    /// <param name="hidden">Whether that start goes straight to the tray, without showing the window.</param>
    public static bool Apply(bool enabled, bool hidden)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null)
            {
                return false;
            }

            if (enabled)
            {
                var executable = Environment.ProcessPath;
                if (string.IsNullOrEmpty(executable))
                {
                    return false;
                }

                key.SetValue(AppInfo.Name, Command(executable, hidden), RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppInfo.Name, throwOnMissingValue: false);
            }

            RemoveLeftovers(key);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Points the entry the user asked for at this copy of the app, for when its folder has been
    /// moved or renamed since, or the app itself has been renamed (the entry it made under its
    /// earlier name moves to the current one). Never creates an entry out of nothing: without one
    /// there is nothing to repair. Returns true when the entry was changed.
    /// </summary>
    public static bool Repair(bool hidden)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            var executable = Environment.ProcessPath;
            if (key is null || string.IsNullOrEmpty(executable))
            {
                return false;
            }

            var renamed = RemoveLeftovers(key);
            var current = key.GetValue(AppInfo.Name) as string;
            if (current is null && !renamed)
            {
                return false;
            }

            var wanted = Command(executable, hidden);
            if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            key.SetValue(AppInfo.Name, wanted, RegistryValueKind.String);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Removes the entries this app made under its earlier names. An entry of another program
    /// that happens to share one of those names is left alone. Returns true when one was removed.
    /// </summary>
    private static bool RemoveLeftovers(RegistryKey key)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            return false;
        }

        var removed = false;
        foreach (var former in AppInfo.PreviousNames)
        {
            if (FormerName.IsLeftoverStartupCommand(key.GetValue(former) as string, former, executable))
            {
                key.DeleteValue(former, throwOnMissingValue: false);
                removed = true;
            }
        }

        return removed;
    }

    // The flag is what tells a start by Windows from the user opening the app, which always
    // shows the window.
    private static string Command(string executable, bool hidden) =>
        hidden ? $"\"{executable}\" {StartupOptions.MinimizedFlag}" : $"\"{executable}\"";
}
