using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using DropPilot.App.Services;
using DropPilot.Core;

namespace DropPilot.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var options = StartupOptions.Parse(args);
        CrashLog.DataDirectory = string.IsNullOrWhiteSpace(options.DataDirectory) ? null : options.DataDirectory;

        int exitCode;

        // Single instance: if one is already open, ask it to show itself and exit this one.
        using (var instance = SingleInstance.TryAcquire(options.DataDirectory))
        {
            if (instance is null)
            {
                return 0;
            }

            AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                CrashLog.Write(e.Exception);
                e.SetObserved();
            };

            App.Options = options;
            App.Instance = instance;
            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
                exitCode = 0;
            }
            catch (Exception exception)
            {
                CrashLog.Write(exception);
                exitCode = 1;
            }
        }

        // After an update the new version is started here, once the single-instance lock is free.
        if (exitCode == 0 && App.RestartArguments is { } arguments)
        {
            Restart(arguments);
        }

        return exitCode;
    }

    private static void Restart(IReadOnlyList<string> arguments)
    {
        try
        {
            // By name, not by this process's own path: the file this process runs from has been
            // set aside, and the new version now sits where it used to be.
            var executable = Path.Combine(AppContext.BaseDirectory, AppInfo.Name + ".exe");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            CrashLog.Write(exception);
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
}
