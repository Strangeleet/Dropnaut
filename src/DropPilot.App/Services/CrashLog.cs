using System.Globalization;
using DropPilot.Core.Config;

namespace DropPilot.App.Services;

/// <summary>
/// Last resort for recording an unhandled error when the regular log may not be available.
/// Writes to <c>logs/crash.log</c> inside the data folder.
/// </summary>
internal static class CrashLog
{
    private static readonly Lock Gate = new();

    /// <summary>Data folder in use; set at startup when a custom one was specified.</summary>
    public static string? DataDirectory { get; set; }

    public static void Write(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            var directory = new AppPaths(DataDirectory).LogDirectory;
            Directory.CreateDirectory(directory);
            var stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            lock (Gate)
            {
                File.AppendAllText(Path.Combine(directory, "crash.log"), $"[{stamp}] {exception}{Environment.NewLine}");
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Nowhere to write; there is nothing else we can do.
        }
    }
}
