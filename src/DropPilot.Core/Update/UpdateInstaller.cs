using System.IO.Compression;
using System.Security.Cryptography;

namespace DropPilot.Core.Update;

/// <summary>The downloaded package is not what was published, or cannot be installed.</summary>
public sealed class UpdateException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// Downloads a release package, checks it and swaps the app's files for the new ones.
/// Windows does not let a running program be overwritten, but it does let its files be renamed:
/// each file in use is set aside as "name.old", the new one takes its place, and the leftovers are
/// deleted on the next start. If anything fails halfway, everything is put back as it was.
/// </summary>
public sealed class UpdateInstaller
{
    private const long MaxPackageBytes = 400L * 1024 * 1024;
    private const long MaxExtractedBytes = 1024L * 1024 * 1024;
    private const int MaxEntries = 2000;
    private const string BackupSuffix = ".old";

    private readonly HttpClient _client;
    private readonly string _appDirectory;
    private readonly string _workDirectory;
    private readonly string _executableName;

    /// <param name="appDirectory">Folder the app runs from.</param>
    /// <param name="workDirectory">Scratch folder for the download (inside the data folder).</param>
    /// <param name="executableName">File every valid package must contain, e.g. "DropPilot.exe".</param>
    public UpdateInstaller(HttpClient client, string appDirectory, string workDirectory, string executableName)
    {
        _client = client;
        _appDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
        _workDirectory = Path.GetFullPath(workDirectory);
        _executableName = executableName;
    }

    private string CleanupList => Path.Combine(_workDirectory, "cleanup.txt");

    /// <summary>Whether the app's own folder can be written to (it cannot under Program Files, for one).</summary>
    public bool CanInstall()
    {
        try
        {
            var probe = Path.Combine(_appDirectory, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Downloads the package and checks its size and checksum against what GitHub published.
    /// Returns the path of the downloaded file.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseAsset asset, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (asset.Size is <= 0 or > MaxPackageBytes)
        {
            throw new UpdateException("The update package has an unexpected size.");
        }

        Directory.CreateDirectory(_workDirectory);
        var path = Path.Combine(_workDirectory, "package.zip");
        try
        {
            using var response = await _client.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    received += read;
                    if (received > asset.Size)
                    {
                        throw new UpdateException("The download is larger than the published package.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report((double)received / asset.Size);
                }
            }

            if (received != asset.Size)
            {
                throw new UpdateException("The download is incomplete.");
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (asset.Sha256 is not null && !string.Equals(actual, asset.Sha256, StringComparison.Ordinal))
            {
                throw new UpdateException("The downloaded package does not match the published checksum.");
            }

            return path;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>
    /// Replaces the app's files with the ones in the package. On return the new version is in
    /// place and takes effect when the app is started again.
    /// </summary>
    public void Apply(string packagePath)
    {
        var staging = Path.Combine(_workDirectory, "staging");
        TryDeleteDirectory(staging);
        Directory.CreateDirectory(staging);
        try
        {
            var files = Extract(packagePath, staging);
            Swap(staging, files);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new UpdateException("The update could not be installed: " + exception.Message, exception);
        }
        finally
        {
            TryDeleteDirectory(staging);
            TryDelete(packagePath);
        }
    }

    /// <summary>Unpacks into the staging folder. Returns the relative path of every file.</summary>
    private List<string> Extract(string packagePath, string staging)
    {
        var root = staging.EndsWith(Path.DirectorySeparatorChar) ? staging : staging + Path.DirectorySeparatorChar;
        var files = new List<string>();
        long total = 0;
        using var archive = ZipFile.OpenRead(packagePath);
        if (archive.Entries.Count > MaxEntries)
        {
            throw new InvalidDataException("The package has too many files.");
        }

        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            // An entry may not point outside the folder it is unpacked into.
            var target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The package contains a file outside its own folder.");
            }

            total += entry.Length;
            if (total > MaxExtractedBytes)
            {
                throw new InvalidDataException("The package is larger than expected.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            files.Add(Path.GetRelativePath(staging, target));
        }

        if (!files.Contains(_executableName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The package does not contain {_executableName}.");
        }

        return files;
    }

    private void Swap(string staging, List<string> files)
    {
        var done = new List<(string Target, string? Backup)>();
        try
        {
            foreach (var relative in files)
            {
                var target = Path.Combine(_appDirectory, relative);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = target + BackupSuffix;
                    if (File.Exists(backup) && !TryDelete(backup))
                    {
                        // A leftover still in use from an earlier update: set this one aside elsewhere.
                        backup = $"{target}.{Guid.NewGuid():N}{BackupSuffix}";
                    }

                    File.Move(target, backup);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                }

                done.Add((target, backup));
                File.Move(Path.Combine(staging, relative), target);
            }
        }
        catch
        {
            // Put every file back the way it was.
            for (var i = done.Count - 1; i >= 0; i--)
            {
                var (target, backup) = done[i];
                TryDelete(target);
                if (backup is not null)
                {
                    try
                    {
                        File.Move(backup, target);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }

            throw;
        }

        // Remembered so the next start can delete them, once nothing is using them any more.
        var backups = done.Where(static item => item.Backup is not null).Select(static item => item.Backup!).ToList();
        try
        {
            File.AppendAllLines(CleanupList, backups);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes what the previous update left behind. Safe to call on every start.</summary>
    public void CleanUp()
    {
        try
        {
            if (!File.Exists(CleanupList))
            {
                return;
            }

            var remaining = new List<string>();
            foreach (var line in File.ReadAllLines(CleanupList))
            {
                // Only files this class set aside inside the app's own folder are ever deleted.
                var path = line.Trim();
                if (path.Length == 0
                    || !path.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFullPath(path).StartsWith(_appDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(path) && !TryDelete(path))
                {
                    remaining.Add(path);
                }
            }

            if (remaining.Count == 0)
            {
                File.Delete(CleanupList);
            }
            else
            {
                File.WriteAllLines(CleanupList, remaining);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
