using DropPilot.Core;
using Microsoft.Win32;

namespace DropPilot.App.Services;

/// <summary>
/// Launch at Windows startup through the current user's "Run" key (no administrator rights
/// required). The entry is only created or removed when the user changes the option in Settings;
/// once it exists, it is kept pointing at the app if the app's folder moves.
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

            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Points the entry the user asked for at this copy of the app, for when its folder has been
    /// moved or renamed since. Never creates the entry: without one there is nothing to repair.
    /// Returns true when the entry was changed.
    /// </summary>
    public static bool Repair(bool hidden)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            var executable = Environment.ProcessPath;
            if (key is null || string.IsNullOrEmpty(executable) || key.GetValue(AppInfo.Name) is not string current)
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

    // The flag is what tells a start by Windows from the user opening the app, which always
    // shows the window.
    private static string Command(string executable, bool hidden) =>
        hidden ? $"\"{executable}\" {StartupOptions.MinimizedFlag}" : $"\"{executable}\"";
}
