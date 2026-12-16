using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using TrayIcon = ThixSense.Tray.TrayIcon;

namespace ThixSense;

/// <summary>
/// Start-up and end of ThixSense.
///  - Windows: the published ThixSense.exe is also its setup (RunSetupIfRequested).
///  - The look is MatDesktop's theme with ThixSense's accent (DESK-02).
///  - One instance per user and data folder (MatSingleInstance, DESK-05): a second start opens the window of the first one.
///  - "--autostart" (sign-in, with "Start im Infobereich") and "--tray" (after an update) start hidden in the tray / menu bar. After an update
///    asked for in the window (or with the window open) the window shows again (UpdateService.TakeShowWindowAfterUpdate).
///  - "Anwendung ins Tray minimieren" off (TrayBehavior): no icon in the tray, closing the window ends ThixSense, every start shows the window.
///  - The sensor hub polls the source of this computer, "--demo" (or THIXSENSE_DEMO=1) the demo computer; alerts notify.
/// </summary>
public partial class App : Application
{
    public const string TrayArgument = "--tray";

    /// <summary>ThixSense's accent (IDENT-01): MatDesktop derives every accent token of light and dark from it.</summary>
    public const string Accent = "#E11D48";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MatSingleInstance? _instance;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    /// <summary>The program file; the autostart entry points to it.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ThixSense");

    public static App Instance => (App)Current!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // German or English (the system, or the setting Language): MatDesktop's texts, the windows and the core library follow this one choice.
        ApplyLanguage(LanguageForTests ?? SettingsService.Get().Language);
        // the icon of every window (MatWindow.DefaultIcon): the main window, the dialogs, the setup
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // the menu of the program on macOS: Info and Einstellungen of the main window (shown again when it was hidden); ⌘Q ends ThixSense as
        // "Beenden" of the menu bar icon does (a running log ends cleanly)
        MatAppMenu.Install(this, "ThixSense",
            about: () => ShowMainWindow(window => window.ShowAbout()),
            settings: () => ShowMainWindow(window => window.ShowSettings()),
            quit: () => _ = RequestExitAsync());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        _desktop = desktop;
        var args = desktop.Args ?? [];

        var selfTest = Array.IndexOf(args, SelfTest.Argument);
        if (selfTest >= 0)
        {
            var report = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppPaths.DataDirectory, "self-test.txt");
            Dispatcher.UIThread.Post(async () => EndProcess(await SelfTest.RunAsync(report)));
            return;
        }

        if (RunSetupIfRequested(args))
        {
            return;
        }

        if (!TakeSingleInstance())
        {
            EndProcess(0);
            return;
        }

        Start(desktop, args);
    }

    /// <summary>The main window (null during setup).</summary>
    public MainWindow? MainWindow => _mainWindow;

    /// <summary>The main window is on the screen (not only in the tray).</summary>
    public bool IsMainWindowShown => _mainWindow is { IsVisible: true };

    /// <summary>
    /// Ends the process through the main loop. Shutting down straight from OnFrameworkInitializationCompleted (update,
    /// quiet uninstall, second instance) throws "Dispatcher shut down" because the loop has not started yet.
    /// </summary>
    private void EndProcess(int exitCode) => Dispatcher.UIThread.Post(() => _desktop?.Shutdown(exitCode));

    /// <summary>Installed by MatLauncher: its sign-in at MatCloud goes along (in the background; a cloud that does not answer changes nothing).</summary>
    private async Task ConnectFromLauncherAsync()
    {
        if (await Task.Run(() => SyncService.ConnectFromLauncherAsync()) is { } account)
        {
            Ui.Post(() => _trayIcon?.ShowNotification(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
                F("ThixSense gleicht deine Warnungen, Protokolle und Geräte jetzt mit der MatCloud ab (Konto {0}, angemeldet von MatLauncher).",
                    "ThixSense now syncs your alerts, logs and devices with MatCloud (account {0}, signed in by MatLauncher).", account)));
        }
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop, string[] args)
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        desktop.ShutdownRequested += OnShutdownRequested;
        UiWatchdog.Start();
        Log.Info($"ThixSense {AppInfo.Version} starting on {UpdateService.PlatformKey} ({string.Join(' ', args)})");

        ApplyTheme(SettingsService.Get().Theme);
        SettingsService.Changed += (_, settings) => Ui.Post(() => ApplyTheme(settings.Theme));

        // The sensors (and the demo's summary) before the window; what the computer is made of is read in the background – the pages show it when
        // it is there (system_profiler takes seconds on a Mac).
        StartSensors(args);
        _ = SystemInfoService.GetAsync();
        _mainWindow = new MainWindow();
        _mainWindow.ExitRequested += (_, _) => Dispatcher.UIThread.Post(() => ExitApplication());
        _trayIcon = new TrayIcon(this);
        // "Anwendung ins Tray minimieren": the icons only while it is on (Einstellungen › Allgemein changes it at once)
        TrayBehavior.ApplyTrayIcon();
        SettingsService.Changed += (_, _) => Ui.Post(TrayBehavior.ApplyTrayIcon);

        SyncService.Start();
        ComputerService.Start();
        _ = ConnectFromLauncherAsync();
        AlertService.Fired += OnAlertFired;

        // At the sign-in the window stays in the tray (setting "Start im Infobereich"). After an update asked for in the window (or with the
        // window open) the window comes back, even though the restart says "--tray". Without the tray ("Anwendung ins Tray minimieren" off) a
        // start in the background would leave nothing to see: then the window shows.
        var atSignIn = args.Contains(AutostartService.StartupArgument) && SettingsService.Get().StartInTray;
        var startHidden = (args.Contains(TrayArgument) || atSignIn) && !UpdateService.TakeShowWindowAfterUpdate() && TrayBehavior.MinimizeToTray;
        if (!startHidden)
        {
            _mainWindow.ShowFromTray();
        }

        // The compact view at the start (setting "Kompaktansicht beim Start").
        if (SettingsService.Get().OpenCompactAtStart)
        {
            Dispatcher.UIThread.Post(() => Compact.CompactWindow.Open(), DispatcherPriority.Background);
        }

        // Crashed or hung last time: say so, with the report.
        Dispatcher.UIThread.Post(() => Dialogs.ProblemReportDialog.ShowUnseen(), DispatcherPriority.Background);

        // macOS: opening the app again (Finder, Spotlight, Dock) shows the window.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, activation) =>
            {
                if (activation.Kind == ActivationKind.Reopen)
                {
                    ShowMainWindow();
                }
            };
        }

        UpdateCoordinator.Checked += (_, result) =>
        {
            _trayIcon?.SetUpdateAvailable(result.IsUpdateAvailable);
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && !SettingsService.Get().InstallUpdatesAutomatically)
            {
                _trayIcon?.ShowNotification(T("Update verfügbar", "Update available"),
                    F("ThixSense {0} kann installiert werden (Einstellungen › Updates).", "ThixSense {0} can be installed (Settings › Updates).", manifest.Version));
            }
        };
        UpdateCoordinator.Start();

        // After sleep, a network change or a new Wi-Fi the cloud is asked at once.
        NetworkChange.NetworkAvailabilityChanged += (_, availability) =>
        {
            if (availability.IsAvailable)
            {
                SyncService.Kick();
            }
        };
        NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            SyncService.Kick();
        };

        SyncService.StatusChanged += (_, status) =>
        {
            if (status.State == CloudState.SignedOut)
            {
                Ui.Post(() => _trayIcon?.ShowNotification("MatCloud", status.Message, isWarning: true));
            }
        };
    }

    /// <summary>
    /// The sensor hub with the source of this computer – or the demo computer ("--demo", THIXSENSE_DEMO=1: its sensors and its system summary).
    /// Logs left open by a hard end get their end (their files are read and packed: in the background); a log starts with the app when the setting
    /// says so.
    /// </summary>
    private static void StartSensors(string[] args)
    {
        var source = SensorSources.Create(SensorSources.IsDemoRequested(args));
        if (source is DemoSensorSource demo)
        {
            SystemInfoService.UseSummary(demo.Summary);
        }

        SensorHub.Start(source);
        Ui.RunInBackground("Closing the logs of the last run", LogService.StartWithApp);
    }

    /// <summary>An alert fired (TRAY-04): a notification when the rule and the setting want one; a click opens the alerts.</summary>
    private void OnAlertFired(object? sender, AlertEvent alert) => Ui.Post(() =>
    {
        if (!alert.Rule.Notify || !SettingsService.Get().NotifyAlerts)
        {
            return;
        }

        var text = $"{SensorPreferenceService.DisplayName(alert.Sensor)}: {SensorFormat.Value(alert.Sensor, alert.Value)} – {AlertService.Describe(alert.Rule)}";
        _trayIcon?.ShowNotification(F("Warnung: {0}", "Alert: {0}", alert.Rule.Name), text, isWarning: true, navigate: window => window.ShowAlerts());
    });

    /// <summary>"Beenden" from the tray or the menu: a running log ends cleanly on the way out.</summary>
    public Task RequestExitAsync()
    {
        ExitApplication();
        return Task.CompletedTask;
    }

    /// <summary>A notification of ThixSense (a click opens the window).</summary>
    public void Notify(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        _trayIcon?.ShowNotification(title, text, isWarning, navigate);

    /// <summary>Opens the main window (tray, second start, Dock) and optionally navigates.</summary>
    public void ShowMainWindow(Action<MainWindow>? navigate = null)
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        _mainWindow.ShowFromTray();
        navigate?.Invoke(_mainWindow);
    }

    /// <summary>The setting "Erscheinungsbild": Wie das System, Hell, Dunkel (DESK-02).</summary>
    public static void ApplyTheme(ThemeChoice theme) => MatTheme.SetAppearance(theme switch
    {
        ThemeChoice.Light => MatAppearance.Light,
        ThemeChoice.Dark => MatAppearance.Dark,
        _ => MatAppearance.System,
    });

    /// <summary>The language the tests run in, whatever the system and the settings say (set before the test app starts; else an English runner of CI starts the app in English).</summary>
    internal static string? LanguageForTests { get; set; }

    /// <summary>Sets the language of the process (null = the system); at the start, and in the tests and the snapshots.</summary>
    public static string ApplyLanguage(string? setting) => MatLanguage.Apply(setting);

    /// <summary>"Jetzt neu starten" of the setting Language: a new process waits for this one, which ends as Beenden does.</summary>
    public void Restart()
    {
        if (MatRestart.Start())
        {
            ExitApplication();
        }
    }

    /// <summary>
    /// Ends the application (<paramref name="forUpdate"/>: the update of the window or the automatic one, the setup that asks a running
    /// ThixSense to end). A running log ends cleanly (its statistics are saved).
    /// </summary>
    public void ExitApplication(bool forUpdate = false)
    {
        if (EndCleanly(forUpdate ? "for an update" : "on request"))
        {
            _desktop?.Shutdown(0);
        }
    }

    /// <summary>
    /// The system ends ThixSense (macOS: "Beenden" in the menu or the Dock, Cmd+Q, logout, restart; Windows: sign-out, restart, shutdown): the
    /// same clean end as "Beenden" – the log ends with its statistics – and then Avalonia closes the windows and ends the loop itself (the hidden main
    /// window no longer refuses to close, which would cancel the system's request).
    /// </summary>
    internal void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (e.Cancel)
        {
            return;
        }

        EndCleanly("because the system asked");
    }

    /// <summary>
    /// The steps of a clean end, once (false when the end already ran): the compact view, the running log (its statistics are saved), the sensors,
    /// the status sharing, the sync, the tray icon, the main window and the database. A step that fails is logged and the next one runs, so the
    /// end always comes.
    /// </summary>
    private bool EndCleanly(string reason)
    {
        if (_isExiting)
        {
            return false;
        }

        _isExiting = true;
        UiWatchdog.Stop();
        Log.Info($"ThixSense exiting {reason}");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name, Action action)
        {
            var started = watch.ElapsedMilliseconds;
            try
            {
                action();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Error($"Exit step {name} failed", exception);
            }

            if (watch.ElapsedMilliseconds - started > 300)
            {
                Log.Warning($"Exit step {name} took {watch.ElapsedMilliseconds - started} ms");
            }
        }

        Step("compact view", Compact.CompactWindow.CloseCurrent);
        Step("log", () => LogService.Stop());
        Step("sensors", SensorHub.Stop);
        Step("computer status", ComputerService.Stop);
        Step("sync", SyncService.Stop);
        Step("tray icon", () => _trayIcon?.Dispose());
        if (_mainWindow is not null)
        {
            _mainWindow.IsExiting = true;
            Step("main window", _mainWindow.Close);
        }

        Step("database", SenseStore.Close);
        Step("single instance", () => _instance?.Dispose());
        Log.Info($"ThixSense ended after {watch.ElapsedMilliseconds} ms");
        return true;
    }

    /// <summary>
    /// The command line of SETUP-05 with the install options of SETUP-08 (InstallerOptions; a wrong value: exit code 2).
    /// Windows: the published ThixSense.exe is its own setup (InstallService):
    ///  - "--uninstall" (from "Installierte Apps"): the uninstall assistant, or silently with "--quiet".
    ///  - "--quiet [options]" (MatLauncher, ThixInstall, an administrator): installs without a window; "--start" starts it in the tray.
    ///  - "--update [options]" (downloaded by the update check): installs itself silently and starts the installed ThixSense in the tray.
    ///  - started anywhere else than the program folder (e.g. from Downloads): the setup assistant.
    /// Both systems: "--configure [options]" applies the options to the installed ThixSense and ends (macOS: MatLauncher calls
    /// it after it copied the bundle). A development build (not single-file) runs as the application otherwise.
    /// </summary>
    private bool RunSetupIfRequested(string[] args)
    {
        SetupRequest request;
        try
        {
            request = InstallerOptions.Parse(args);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Setup arguments refused: {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            EndProcess(2);
            return true;
        }

        if (request.Action == SetupAction.Configure)
        {
            var executable = OperatingSystem.IsWindows() && InstallService.HasInstalledExecutable ? InstallService.InstalledExecutable : ExecutablePath;
            InstallerOptions.Apply(request.Choices, executable, Log.Info);
            EndProcess(0);
            return true;
        }

        return OperatingSystem.IsWindows() && RunWindowsSetup(request);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunWindowsSetup(SetupRequest request)
    {
        if (request.Action == SetupAction.Uninstall)
        {
            if (request.Quiet)
            {
                if (InstallService.Uninstall(deleteUserData: false, Log.Info))
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
                return true;
            }

            Setup.ThixSenseSetup.Run(isUninstall: true, removeProgramFolder =>
            {
                if (removeProgramFolder)
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
            });
            return true;
        }

        if (request.Action is SetupAction.Install or SetupAction.Update)
        {
            var exitCode = 0;
            try
            {
                InstallService.Install(ExecutablePath, request.Choices, Log.Info);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(request.Action == SetupAction.Update ? "Update failed" : "Quiet install failed", exception);
                Console.Error.WriteLine(exception.Message);
                exitCode = 1;
            }

            // an update starts ThixSense again in the tray; a quiet install only with "--start"
            if ((request.Action == SetupAction.Update || request.Start) && InstallService.HasInstalledExecutable)
            {
                InstallService.StartInstalled(TrayArgument);
            }

            EndProcess(exitCode);
            return true;
        }

#if SINGLE_FILE
        const bool isPublishedBuild = true;
#else
        const bool isPublishedBuild = false;
#endif
        if (isPublishedBuild && !InstallService.IsInstalledExecutable(ExecutablePath))
        {
            Setup.ThixSenseSetup.Run(isUninstall: false, _ => EndProcess(0));
            return true;
        }

        return false;
    }

    /// <summary>
    /// One instance per user and data folder (MatSingleInstance, DESK-05: a named mutex and a pipe, on macOS a lock file
    /// and a socket): a second start hands its arguments to the first one, which shows its window, and ends. A development
    /// run with its own THIXSENSE_DATA_DIR does not meet the installed one. On Windows the setup may also ask the running
    /// instance to end (ListenForExitSignal).
    /// </summary>
    private bool TakeSingleInstance()
    {
        _instance = new MatSingleInstance(AppInfo.ProductName, AppPaths.HasOverride ? AppPaths.DataDirectory : null);
        _instance.SecondStart += (_, _) => Ui.Post(() => ShowMainWindow());
        if (!_instance.TryClaim(_desktop?.Args ?? []))
        {
            Log.Info("ThixSense runs already: its window was asked to show");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            ListenForExitSignal();
        }

        return true;
    }

    /// <summary>
    /// The setup asks a running ThixSense to end (install, update, uninstall); an update starts ThixSense again afterwards.

    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForExitSignal()
    {
        if (AppPaths.HasOverride)
        {
            return; // a development run with its own data folder is none of the setup's business
        }

        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstallService.ExitSignalName);
        var listener = new Thread(() =>
        {
            exitSignal.WaitOne();
            Ui.Post(() =>
            {
                Log.Info("Setup asked ThixSense to end");
                ExitApplication(forUpdate: true);
            });
        })
        {
            IsBackground = true,
            Name = "ThixSense exit signal listener",
        };
        listener.Start();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error", e.Exception);
        e.Handled = true;
        if (e.Exception is BusinessException business)
        {
            _trayIcon?.ShowNotification("ThixSense", business.Message, isWarning: true);
            return;
        }

        _trayIcon?.ShowNotification(T("Unerwarteter Fehler", "Unexpected error"),
            F("{0} – Details im Protokoll ({1}).", "{0} – details in the log ({1}).", e.Exception.Message, AppPaths.LogDirectory), isWarning: true);
    }
}
