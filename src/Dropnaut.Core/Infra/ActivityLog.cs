using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Dropnaut.Core.Infra;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Success = 2,
    Warning = 3,
    Error = 4,
}

public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Message, string? Detail = null);

public interface IActivityLog
{
    void Write(LogLevel level, string message, string? detail = null);
}

public static class ActivityLogExtensions
{
    public static void Debug(this IActivityLog log, string message) => log.Write(LogLevel.Debug, message);

    public static void Info(this IActivityLog log, string message) => log.Write(LogLevel.Info, message);

    public static void Success(this IActivityLog log, string message) => log.Write(LogLevel.Success, message);

    public static void Warn(this IActivityLog log, string message, string? detail = null) => log.Write(LogLevel.Warning, message, detail);

    public static void Error(this IActivityLog log, string message, string? detail = null) => log.Write(LogLevel.Error, message, detail);

    public static void Error(this IActivityLog log, string message, Exception exception) =>
        log.Write(LogLevel.Error, message, Describe(exception));

    public static void Warn(this IActivityLog log, string message, Exception exception) =>
        log.Write(LogLevel.Warning, message, Describe(exception));

    /// <summary>Short summary of an exception (type and message of the whole chain), no stack trace.</summary>
    public static string Describe(Exception exception)
    {
        var builder = new StringBuilder();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (builder.Length > 0)
            {
                builder.Append(" ← ");
            }

            builder.Append(current.GetType().Name).Append(": ").Append(current.Message);
        }

        return builder.ToString();
    }
}

/// <summary>
/// Activity log: keeps the latest entries in memory for the UI and, optionally,
/// writes them to a daily file from a background task.
/// All text goes through <see cref="SecretRedactor"/> before being stored.
/// </summary>
public sealed class ActivityLog : IActivityLog, IAsyncDisposable
{
    private const int FileRetentionDays = 7;

    private readonly Lock _gate = new();
    private readonly LogEntry[] _ring;
    private readonly TimeProvider _clock;
    private readonly SecretRedactor _redactor;
    private readonly Channel<LogEntry>? _fileQueue;
    private readonly Task? _fileTask;
    private int _start;
    private int _count;

    public ActivityLog(int capacity = 1500, string? logDirectory = null, SecretRedactor? redactor = null, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _ring = new LogEntry[capacity];
        _clock = clock ?? TimeProvider.System;
        _redactor = redactor ?? new SecretRedactor();
        if (logDirectory is not null)
        {
            _fileQueue = Channel.CreateUnbounded<LogEntry>(new UnboundedChannelOptions { SingleReader = true });
            _fileTask = Task.Run(() => PumpFileAsync(logDirectory, _fileQueue.Reader));
        }
    }

    /// <summary>Raised on the thread that writes the entry; subscribers must be fast.</summary>
    public event Action<LogEntry>? EntryAdded;

    /// <summary>Minimum level kept in memory (the file receives everything).</summary>
    public LogLevel MinimumMemoryLevel { get; set; } = LogLevel.Info;

    public SecretRedactor Redactor => _redactor;

    public void Write(LogLevel level, string message, string? detail = null)
    {
        var entry = new LogEntry(
            _clock.GetLocalNow(),
            level,
            _redactor.Redact(message),
            detail is null ? null : _redactor.Redact(detail));

        _fileQueue?.Writer.TryWrite(entry);
        if (level < MinimumMemoryLevel)
        {
            return;
        }

        lock (_gate)
        {
            var index = (_start + _count) % _ring.Length;
            _ring[index] = entry;
            if (_count < _ring.Length)
            {
                _count++;
            }
            else
            {
                _start = (_start + 1) % _ring.Length;
            }
        }

        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate)
        {
            var result = new LogEntry[_count];
            for (var i = 0; i < _count; i++)
            {
                result[i] = _ring[(_start + i) % _ring.Length];
            }

            return result;
        }
    }

    public static string FormatLine(LogEntry entry)
    {
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{entry.Time:yyyy-MM-dd HH:mm:ss.fff} [{LevelTag(entry.Level)}] {entry.Message}");
        return entry.Detail is null ? line : $"{line} :: {entry.Detail}";
    }

    private static string LevelTag(LogLevel level) => level switch
    {
        LogLevel.Debug => "DBG",
        LogLevel.Info => "INF",
        LogLevel.Success => "OK ",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        _ => "???",
    };

    private static async Task PumpFileAsync(string directory, ChannelReader<LogEntry> reader)
    {
        try
        {
            Directory.CreateDirectory(directory);
            PruneOldFiles(directory);
            var builder = new StringBuilder();
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                builder.Clear();
                string? fileName = null;
                while (reader.TryRead(out var entry))
                {
                    var name = string.Create(CultureInfo.InvariantCulture, $"{entry.Time:yyyyMMdd}.log");
                    if (fileName is not null && name != fileName)
                    {
                        await AppendAsync(directory, fileName, builder).ConfigureAwait(false);
                    }

                    fileName = name;
                    builder.AppendLine(FormatLine(entry));
                }

                if (fileName is not null)
                {
                    await AppendAsync(directory, fileName, builder).ConfigureAwait(false);
                }
            }
        }
        catch (Exception)
        {
            // File logging is best effort: a full disk or a denied permission
            // must not bring the app down.
        }
    }

    private static async Task AppendAsync(string directory, string fileName, StringBuilder builder)
    {
        await File.AppendAllTextAsync(Path.Combine(directory, fileName), builder.ToString()).ConfigureAwait(false);
        builder.Clear();
    }

    private static void PruneOldFiles(string directory)
    {
        var limit = DateTime.UtcNow.AddDays(-FileRetentionDays);
        foreach (var file in Directory.EnumerateFiles(directory, "*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < limit)
                {
                    File.Delete(file);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_fileQueue is not null && _fileTask is not null)
        {
            _fileQueue.Writer.TryComplete();
            await _fileTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

/// <summary>
/// Second line of defense for secrets: although the code must never log the token,
/// any text containing it is masked before it reaches memory or disk. Besides the secrets it has
/// been told about, it masks anything that has the shape of a token being passed along, so that
/// one it was never told about does not get through either.
/// </summary>
public sealed partial class SecretRedactor
{
    private const string Mask = "[redacted]";

    private readonly Lock _gate = new();
    private string[] _secrets = [];

    public void Register(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || secret.Length < 8)
        {
            return;
        }

        lock (_gate)
        {
            if (Array.IndexOf(_secrets, secret) < 0)
            {
                _secrets = [.. _secrets, secret];
            }
        }
    }

    public string Redact(string text)
    {
        var secrets = _secrets;
        foreach (var secret in secrets)
        {
            if (text.Contains(secret, StringComparison.Ordinal))
            {
                text = text.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }

        return text.Contains("token", StringComparison.OrdinalIgnoreCase)
               || text.Contains("OAuth", StringComparison.OrdinalIgnoreCase)
               || text.Contains("Bearer", StringComparison.OrdinalIgnoreCase)
            ? TokenShape().Replace(text, "${lead}" + Mask)
            : text;
    }

    [GeneratedRegex(@"(?<lead>access_token=|auth_token""\s*:\s*""|\b(?:OAuth|Bearer)\s+)[A-Za-z0-9]{16,}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TokenShape();
}
