namespace Dropnaut.Core;

/// <summary>
/// Application identity. <c>Name</c> and <c>Version</c> are generated at build time from
/// <c>Directory.Build.props</c>, the only place where the name is defined.
/// </summary>
public static partial class AppInfo
{
    /// <summary>
    /// Names the app had before, newest first. What an installation keeps under the app's name
    /// (the data folder, the session's encryption, the start-up entry) is looked up under these
    /// too, and brought over to the current name.
    /// </summary>
    public static IReadOnlyList<string> PreviousNames { get; } =
        FormerNames.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Name of the mutex that guarantees a single instance per user.</summary>
    public static string SingleInstanceMutexName => $@"Local\{Name}.SingleInstance";

    /// <summary>Named event a second instance uses to ask the first one to show itself.</summary>
    public static string ActivationEventName => $@"Local\{Name}.Activate";
}
