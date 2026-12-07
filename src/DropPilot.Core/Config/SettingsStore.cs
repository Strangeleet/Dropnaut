using System.Text.Json;

namespace DropPilot.Core.Config;

/// <summary>
/// Loads and saves <see cref="AppSettings"/>. Writes are atomic (temp file + replace)
/// so a power cut cannot leave the file half-written.
/// </summary>
public sealed class SettingsStore
{
    private readonly string _path;
    private readonly Lock _gate = new();

    public SettingsStore(string path)
    {
        _path = path;
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using var stream = File.OpenRead(_path);
                var settings = JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings);
                if (settings is not null)
                {
                    settings.Priority ??= [];
                    settings.Exclude ??= [];
                    settings.Migrate();
                    return settings;
                }
            }
        }
        catch (JsonException)
        {
            // Corrupt file: keep a copy and start with the defaults.
            TryBackupCorrupt();
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(settings, SettingsJsonContext.Default.AppSettings);
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllBytes(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
    }

    private void TryBackupCorrupt()
    {
        try
        {
            File.Copy(_path, _path + ".corrupt", overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
