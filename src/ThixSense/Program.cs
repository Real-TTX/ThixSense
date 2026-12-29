using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Sensors;
using ThixSense.Core.Sensors.Windows;

namespace ThixSense;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup; "--snapshot" draws the windows headless,
    /// "--self-test" checks the published program. The application ends through "Beenden" (tray / menu bar) – when its window closes only with
    /// "Anwendung ins Tray minimieren" off (TrayBehavior).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // "Jetzt neu starten" of the setting Language: the new process waits until the old one has ended (DESK-05)
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // The Windows sensor service ("--sensor-service", LocalSystem under the service control manager, or "--console") and the elevated jobs
        // ("--elevated <job.json> <sha256>") come first: no window, no settings, no single instance – and the service chooses its data folder
        // (the admin-only service folder) before anything reads it.
        if (args.Length > 0 && args[0] == SensorServiceManager.ServiceArgument && OperatingSystem.IsWindows())
        {
            return WindowsSensors.RunService(args);
        }

        if (args.Length > 0 && args[0] == ElevationService.HostArgument)
        {
            ProblemReports.Install(showMessageBox: false);
            return args.Length >= 3 ? ElevationService.RunHost(args[1], args[2]) : 2;
        }

        // "--sensors-report <file>": the platform source's status, catalog and values plus the system report (no window).
        if (args.Contains(SensorsReport.Argument))
        {
            ProblemReports.Install(showMessageBox: false);
            return SensorsReport.Write(args);
        }

        // First of all: no error ends ThixSense without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        ThixSense.Core.Infrastructure.ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(ThixSense.Core.Infrastructure.AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "thixsense-snapshot" : "thixsense-self-test", Guid.NewGuid().ToString("N")));
        }

        // The snapshots draw the windows headless: no screen, no tray, no shortcut, no single-instance check, no real sensor.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMatFonts()
            // "Anwendung ins Tray minimieren" on: it starts in the menu bar only, the Dock shows it while its window is open (TrayBehavior);
            // off: an ordinary app in the Dock (a click on it shows the window again).
            // The menu of the program with its own items instead of Avalonia's (MatAppMenu reads DisableDefaultApplicationMenuItems; not
            // UseMatAppMenu: Avalonia keeps only the last MacOSPlatformOptions).
            .With(new MacOSPlatformOptions { ShowInDock = !ThixSense.Core.Business.SettingsService.Get().MinimizeToTray, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
