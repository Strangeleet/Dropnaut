namespace Dropnaut.Core.Config;

/// <summary>
/// What an installation made under an earlier name of the app left behind, so that renaming the
/// app does not sign anyone out or lose their settings.
/// </summary>
public static class FormerName
{
    /// <summary>
    /// Brings the data folder of an earlier name over to the current one: the folder is renamed,
    /// or, when Windows will not let go of it, its files are moved one by one. Does nothing when
    /// the current folder already exists. Returns the folder taken over, or null.
    /// </summary>
    public static string? AdoptDataDirectory() => AdoptDataDirectory(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, AppInfo.PreviousNames);

    internal static string? AdoptDataDirectory(string root, string name, IEnumerable<string> formerNames)
    {
        var target = Path.Combine(root, name);
        if (Directory.Exists(target))
        {
            return null;
        }

        foreach (var former in formerNames)
        {
            var source = Path.Combine(root, former);
            if (!Directory.Exists(source))
            {
                continue;
            }

            try
            {
                Directory.Move(source, target);
                return source;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Something has the old folder open, or a file in it.
                return MoveFiles(source, target) ? source : null;
            }
        }

        return null;
    }

    /// <summary>The program a start-up command runs: the quoted part, or everything up to the first space.</summary>
    public static string? ExecutableOf(string? command)
    {
        var text = command?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        var space = text.IndexOf(' ');
        return space < 0 ? text : text[..space];
    }

    /// <summary>
    /// Whether a start-up entry named after an earlier name of the app is this app's own leftover
    /// and not another program's that happens to share the name: it runs "name.exe" from the folder
    /// this copy is in, or from a place where that file no longer is.
    /// </summary>
    public static bool IsLeftoverStartupCommand(string? command, string formerName, string currentExecutable)
    {
        var executable = ExecutableOf(command);
        if (executable is null || !string.Equals(Path.GetFileName(executable), formerName + ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(executable));
            var ownFolder = Path.GetDirectoryName(Path.GetFullPath(currentExecutable));
            return string.Equals(folder, ownFolder, StringComparison.OrdinalIgnoreCase) || !File.Exists(executable);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Moves every file that can be moved, keeping the folders they were in, and removes what is
    /// left empty. A file in use stays behind, in its folder. Returns true when a file was moved.
    /// </summary>
    private static bool MoveFiles(string source, string target)
    {
        var moved = false;
        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList())
            {
                try
                {
                    var destination = Path.Combine(target, Path.GetRelativePath(source, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Move(file, destination, overwrite: false);
                    moved = true;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        RemoveEmptyFolders(source);
        if (!moved)
        {
            // Nothing came over: no half-made folder that would pass for the app's own next time.
            RemoveEmptyFolders(target);
        }

        return moved;
    }

    private static void RemoveEmptyFolders(string root)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return;
            }

            // Deepest first, so that a folder holding only empty folders goes too.
            var folders = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length)
                .Append(root)
                .ToList();
            foreach (var folder in folders)
            {
                try
                {
                    Directory.Delete(folder, recursive: false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Not empty, or in use: it stays.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
