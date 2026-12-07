using System.Globalization;
using Dropnaut.Core.Config;
using Dropnaut.Core.Infra;

namespace Dropnaut.App.Services;

/// <summary>
/// Last resort for recording an unhandled error when the regular log may not be available.
/// Writes to <c>logs/crash.log</c> inside the data folder, through the same filter for secrets
/// as the regular log.
/// </summary>
internal static class CrashLog
{
    private static readonly Lock Gate = new();
    private static readonly SecretRedactor Unaware = new();

    /// <summary>The app's filter for secrets, once there is one; it knows the session's token.</summary>
    public static SecretRedactor? Redactor { get; set; }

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
                var text = (Redactor ?? Unaware).Redact(exception.ToString());
                File.AppendAllText(Path.Combine(directory, "crash.log"), $"[{stamp}] {text}{Environment.NewLine}");
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Nowhere to write; there is nothing else we can do.
        }
    }
}
