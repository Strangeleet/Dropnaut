using System.Runtime;
using System.Runtime.InteropServices;

namespace DropPilot.App.Services;

/// <summary>
/// Reduces memory usage while the app is hidden in the tray, which is where it spends most of
/// its time: compacts the managed heap and returns unused pages to the OS. Anything needed
/// later is reloaded on demand.
/// </summary>
internal static class MemoryTrimmer
{
    private static int _running;

    /// <summary>Runs the trim in the background. Concurrent calls are ignored.</summary>
    public static void TrimInBackground(ImageLoader? images)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                images?.TrimMemory();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                _ = K32EmptyWorkingSet(GetCurrentProcess());
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        });
    }

    // Signatures that need no marshalling: no unsafe code and no runtime code generation required.
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int K32EmptyWorkingSet(nint process);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetCurrentProcess();
}
