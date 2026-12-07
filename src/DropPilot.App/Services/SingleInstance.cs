using System.Security.Cryptography;
using System.Text;
using DropPilot.Core;

namespace DropPilot.App.Services;

/// <summary>
/// Ensures a single instance per data folder. If one is already running, the second asks it to
/// show its window (through a named event) and exits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activation;
    private RegisteredWaitHandle? _registration;

    private SingleInstance(Mutex mutex, EventWaitHandle activation)
    {
        _mutex = mutex;
        _activation = activation;
    }

    /// <summary>
    /// Tries to become the primary instance. Returns null if another one already exists, which is
    /// also signaled to come to the foreground.
    /// </summary>
    public static SingleInstance? TryAcquire(string? customDataDirectory)
    {
        var suffix = Suffix(customDataDirectory);
        var mutex = new Mutex(initiallyOwned: false, AppInfo.SingleInstanceMutexName + suffix);
        bool owned;
        try
        {
            owned = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous instance died without releasing it: the mutex is now ours.
            owned = true;
        }

        var activationName = AppInfo.ActivationEventName + suffix;
        if (!owned)
        {
            mutex.Dispose();
            try
            {
                if (EventWaitHandle.TryOpenExisting(activationName, out var existing))
                {
                    using (existing)
                    {
                        existing.Set();
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException)
            {
            }

            return null;
        }

        var activation = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, activationName);
        return new SingleInstance(mutex, activation);
    }

    /// <summary>Registers what to do when another instance asks this one to show itself.</summary>
    public void OnActivationRequested(Action callback)
    {
        _registration?.Unregister(null);
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activation,
            (_, timedOut) =>
            {
                if (!timedOut)
                {
                    callback();
                }
            },
            state: null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    // A different data folder (the --data-dir option) counts as a separate installation.
    private static string Suffix(string? customDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(customDataDirectory))
        {
            return string.Empty;
        }

        var normalized = Path.GetFullPath(customDataDirectory).TrimEnd('\\', '/').ToUpperInvariant();
        return "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)), 0, 6);
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _activation.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // The mutex is owned by another thread; it is released when the process exits.
        }

        _mutex.Dispose();
    }
}
