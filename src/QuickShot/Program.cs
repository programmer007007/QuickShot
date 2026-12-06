using QuickShot.Core;
using QuickShot.UI;

namespace QuickShot;

internal static class Program
{
    private const string MutexName = @"Local\QuickShot.SingleInstance";
    private const string ActivateEventName = @"Local\QuickShot.Activate";

    /// <summary>Command line: --minimized (used by autostart), --capture region|window|fullscreen|monitor|last,
    /// --autostart on|off (used by the installer).</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Another instance owns the tray icon: ask it to show its main window, then exit.
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ActivateEventName);
                evt.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ReportCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task exception", e.Exception); e.SetObserved(); };

        Log.Info($"QuickShot starting, args: {string.Join(' ', args)}");

        using var services = new AppServices();
        ApplyAutoStartArg(services, args);
        using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var listener = new Thread(() =>
        {
            while (activateEvent.WaitOne())
                services.RaiseActivationRequested();
        }) { IsBackground = true, Name = "QuickShot.ActivationListener" };
        listener.Start();

        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        CaptureMode? startupCapture = ParseCaptureArg(args);

        Application.Run(new TrayApplicationContext(services, minimized || startupCapture is not null, startupCapture));
        Log.Info("QuickShot exiting");
    }

    private static void ApplyAutoStartArg(AppServices services, string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length) return;
        bool? enable = args[i + 1].ToLowerInvariant() switch { "on" or "true" or "1" => true, "off" or "false" or "0" => false, _ => null };
        if (enable is null) return;
        services.Settings.Current.AutoStart = enable.Value;
        services.Settings.Save(); // the tray applies it to the Run key on startup
    }

    private static CaptureMode? ParseCaptureArg(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length) return null;
        return args[i + 1].ToLowerInvariant() switch
        {
            "region" => CaptureMode.Region,
            "window" => CaptureMode.Window,
            "fullscreen" or "full" => CaptureMode.FullScreen,
            "monitor" => CaptureMode.ActiveMonitor,
            "last" => CaptureMode.LastRegion,
            _ => null,
        };
    }

    private static void ReportCrash(Exception? ex)
    {
        Log.Error("Unhandled exception", ex);
        try
        {
            MessageBox.Show($"QuickShot hit an unexpected error:\n\n{ex?.Message}\n\nDetails are in {AppPaths.LogDir}",
                "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }
}
