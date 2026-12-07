using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DropPilot.App.Localization;
using DropPilot.App.Services;
using DropPilot.Core.Infra;

namespace DropPilot.App.ViewModels;

public sealed class LogEntryViewModel(LogEntry entry)
{
    public LogEntry Entry { get; } = entry;

    public string Time { get; } = entry.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public string Message { get; } = entry.Message;

    public string? Detail { get; } = entry.Detail;

    public bool HasDetail { get; } = !string.IsNullOrEmpty(entry.Detail);

    public bool IsDebug { get; } = entry.Level == LogLevel.Debug;

    public bool IsSuccess { get; } = entry.Level == LogLevel.Success;

    public bool IsWarning { get; } = entry.Level == LogLevel.Warning;

    public bool IsError { get; } = entry.Level == LogLevel.Error;
}

/// <summary>Readable activity log, most recent first. Its lines are always in English.</summary>
public sealed partial class ActivityViewModel : ObservableObject, IDisposable
{
    private const int Capacity = 1500;

    private readonly AppHost _host;
    private readonly ConcurrentQueue<LogEntry> _pending = new();
    private int _drainScheduled;
    private bool _disposed;

    public ActivityViewModel(AppHost host)
    {
        _host = host;
        foreach (var entry in host.Log.Snapshot())
        {
            Entries.Insert(0, new LogEntryViewModel(entry));
        }

        IsEmpty = Entries.Count == 0;
        host.Log.EntryAdded += OnEntryAdded;
    }

    public ObservableCollection<LogEntryViewModel> Entries { get; } = [];

    /// <summary>Raised (on the interface thread) for every new entry.</summary>
    public event Action<LogEntry>? EntryShown;

    /// <summary>Copies text to the clipboard; assigned by the window.</summary>
    public Func<string, Task>? CopyText { get; set; }

    [ObservableProperty]
    public partial bool ShowDebug { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    /// <summary>Reminder, in languages other than English, that the log itself is in English.</summary>
    public string Note { get; } = Loc.T("Activity.Note");

    public bool HasNote => Note.Length > 0;

    partial void OnShowDebugChanged(bool value) =>
        _host.Log.MinimumMemoryLevel = value ? LogLevel.Debug : LogLevel.Info;

    // Arrives from any thread: queued, then drained in one go on the interface thread.
    private void OnEntryAdded(LogEntry entry)
    {
        _pending.Enqueue(entry);
        if (Interlocked.Exchange(ref _drainScheduled, 1) == 0)
        {
            Dispatcher.UIThread.Post(Drain, DispatcherPriority.Background);
        }
    }

    private void Drain()
    {
        Interlocked.Exchange(ref _drainScheduled, 0);
        if (_disposed)
        {
            return;
        }

        while (_pending.TryDequeue(out var entry))
        {
            Entries.Insert(0, new LogEntryViewModel(entry));
            EntryShown?.Invoke(entry);
        }

        while (Entries.Count > Capacity)
        {
            Entries.RemoveAt(Entries.Count - 1);
        }

        IsEmpty = Entries.Count == 0;
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (CopyText is null)
        {
            return;
        }

        var builder = new StringBuilder();
        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            builder.AppendLine(ActivityLog.FormatLine(Entries[i].Entry));
        }

        await CopyText(builder.ToString());
    }

    [RelayCommand]
    private void Clear()
    {
        Entries.Clear();
        IsEmpty = true;
    }

    [RelayCommand]
    private void OpenLogFolder() => _host.OpenFolder(_host.Paths.LogDirectory);

    public void Dispose()
    {
        _disposed = true;
        _host.Log.EntryAdded -= OnEntryAdded;
    }
}
