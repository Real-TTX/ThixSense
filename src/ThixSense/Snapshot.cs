using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Controls;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense;

/// <summary>
/// "ThixSense --snapshot &lt;folder&gt;": draws the windows of ThixSense into PNG files without a screen (Avalonia headless with Skia, the real
/// windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of the design system and of
/// docs/images, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the demo desktop "ANNA-PC" as the sensor source
/// (ten minutes of history ticked in before the pictures), the sample alerts, logs and computers, a pinned clock (30.11.2026 14:32), version
/// 1.0.0 on the release channel and a fixed computer name: no real sensor, tray icon, registry value, network or update check is touched.
/// Every page and state: the overview, the sensor table (normal and tight rows) and a sensor, System with four of its tabs, the logs (list, a
/// log's chart and statistics, the start form), the alerts (list and form), the devices (the way to the cloud, the list and a computer – the
/// cloud pretended for these), the settings tabs of the sensors, the cloud sign-in, About, the folded menu, the compact view in its three sizes,
/// the notification, the tray icons and the value icons of the tray.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Monday, 30 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 30, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\ThixSense";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\ThixSense";
    private const string CloudAddress = "https://cloud.example.com";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-overview", "main-sensors", "main-sensors-compact", "main-sensor", "main-system", "main-system-cpu", "main-system-memory", "main-system-drives",
        "main-logs", "main-log", "main-log-statistics", "main-log-start", "main-alerts", "main-alert", "main-devices-connect", "main-devices", "main-device",
        "main-settings", "main-settings-compact", "main-settings-tray", "main-settings-logs", "main-settings-sensors", "main-cloud", "main-cloud-code",
        "main-about", "main-folded", "compact-small", "compact-medium", "compact-large", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-macos.png", "tray-values.png",
    ];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixSense {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        SenseStore.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            SampleData.Create();
            // the logs go where Anna keeps them (the temporary data folder of the pictures would show its random name)
            SettingsService.Update(settings => settings with
            {
                // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
                Language = MatDesktop.MatLanguage.Setting,
                Logging = settings.Logging with { Folder = OperatingSystem.IsMacOS() ? "/Users/anna/Documents/ThixSense-Protokolle" : OperatingSystem.IsLinux() ? "/home/anna/Dokumente/ThixSense-Protokolle" : @"C:\Users\Anna\Documents\ThixSense-Protokolle" },
            });
            TickHistory();
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderCompact(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
            RenderTrayValues(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    /// <summary>Ten minutes of the demo desktop, one tick a second up to the moment of the pictures: statistics and history to show.</summary>
    private static void TickHistory()
    {
        for (var second = 600; second >= 0; second--)
        {
            AppClock.Pin(Moment.AddSeconds(-second));
            SensorHub.PollOnceForTests();
        }

        AppClock.Pin(Moment);
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, ThixSenseSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.ThixSenseSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            // the words of InstallService's steps
            run.Progress.Report(new MatSetupReport(F("Installiere ThixSense nach {0}", "Installing ThixSense to {0}", ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Autostart bei der Windows-Anmeldung eingerichtet", "Start at Windows sign-in set up"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;
        Settle(window, waitLonger: true);
        void Shot(string name, Action show, bool waitLonger = true)
        {
            show();
            Settle(window, waitLonger);
            Save(window, folder, $"main-{name}-{theme}.png", report);
        }

        Shot("overview", window.ShowOverview);

        // Sensoren: the table, the tight rows, one sensor
        Shot("sensors", () => window.ShowSensors());
        Shot("sensors-compact", () => window.SensorsPage.CompactDensity.IsChecked = true);
        window.SensorsPage.CompactDensity.IsChecked = false;
        Shot("sensor", () => window.ShowSensor("demo/cpu/temperature/package"));
        window.SensorsPage.ShowList();

        // System: the summary and three of its tabs
        Shot("system", window.ShowSystem);
        foreach (var (name, tab) in new[] { ("cpu", SummaryView.CpuTab), ("memory", SummaryView.MemoryTab), ("drives", SummaryView.DrivesTab) })
        {
            Shot($"system-{name}", () => window.SystemPage.Summary.SelectTab(tab), waitLonger: false);
        }

        window.SystemPage.Summary.SelectTab(SummaryView.OverviewTab);

        // Protokolle: the list, a log's chart and statistics, the form that starts one
        // the list and a log's values are read off the UI thread: each picture waits for them
        Shot("logs", () =>
        {
            window.ShowLogs();
            WaitUntil(() => !window.LogsPage.IsLoading && window.LogsPage.Logs.Count > 0);
        });
        var log = LogService.List().First(session => session.ComputerId == SampleData.DesktopId);
        Shot("log", () =>
        {
            window.ShowLog(log.Id);
            WaitUntil(() => !window.LogsPage.Form.IsReadingSamples);
        });
        Shot("log-statistics", () => window.LogsPage.Form.SelectTab(Pages.LogForm.StatisticsTab), waitLonger: false);
        Shot("log-start", () => window.LogsPage.ShowStart());
        window.LogsPage.ShowList();

        // Warnungen: the list and the form of a rule for a sensor of this computer
        Shot("alerts", window.ShowAlerts);
        var rule = AlertService.List().First(candidate => candidate.SensorKey.Length > 0);
        Shot("alert", () => window.ShowAlert(rule.Id));
        window.AlertsPage.ShowList();

        // Geräte: without the cloud the way to it; connected the computers of the account and one of them
        Shot("devices-connect", window.ShowDevices);
        SettingsService.UpdateCloud(_ => new Core.Models.CloudSettings
        {
            ServerUrl = CloudAddress, UserName = "anna", DisplayName = "Anna Berger", DeviceName = MachineName, DeviceId = 7,
        });
        Shot("devices", () => window.DevicesPage.ShowList());
        Shot("device", () => window.DevicesPage.ShowDetail(ComputerService.Get(SampleData.MacBookId)!));
        window.DevicesPage.ShowList();
        SettingsService.UpdateCloud(_ => new Core.Models.CloudSettings());

        // Einstellungen: every tab of the sensors, then the cloud sign-in
        foreach (var (name, tab) in new[]
                 {
                     ("settings", Pages.SettingsPage.GeneralTab), ("settings-compact", Pages.SettingsPage.CompactTab), ("settings-tray", Pages.SettingsPage.TrayTab),
                     ("settings-logs", Pages.SettingsPage.LogsTab), ("settings-sensors", Pages.SettingsPage.SensorsTab),
                 })
        {
            Shot(name, () =>
            {
                window.ShowSettings(tab);
                if (tab == Pages.SettingsPage.SensorsTab)
                {
                    // the state of the sensor service is asked off the UI thread: the picture waits for the (pinned) answer
                    Wait(window.SettingsPage.LoadServiceAsync());
                }
            }, waitLonger: false);
        }

        // The cloud tab: the sign-in in the browser first, then the code it shows while the person confirms it there (no network: the code is
        // a fixed one).
        window.ShowSettings(Pages.SettingsPage.CloudTab);
        var settingsPage = window.SettingsPage;
        settingsPage.ServerUrlBox.Text = CloudAddress;
        Settle(window);
        Save(window, folder, $"main-cloud-{theme}.png", report);
        settingsPage.ShowBrowserCode(new DeviceLinkStart("KXQ4-7MPA", $"{CloudAddress}/Connect?code=KXQ4-7MPA", "", 600, 2));
        Settle(window);
        Save(window, folder, $"main-cloud-code-{theme}.png", report);
        settingsPage.ShowSignInWay(password: false);
        Settle(window);

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (Pages.AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixSense" : DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowOverview();
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>The compact view in its three sizes: small with one column, medium with two and minimum/maximum, large with the hardware too.</summary>
    private static void RenderCompact(string folder, string theme, SnapshotReport report)
    {
        var options = SensorPreferenceService.Get().Compact;
        foreach (var (size, name, columns, minMax, hardware) in new[]
                 {
                     (CompactSize.Small, "small", 1, false, false), (CompactSize.Medium, "medium", 2, true, false), (CompactSize.Large, "large", 2, true, true),
                 })
        {
            SettingsService.Update(settings => settings with { Compact = settings.Compact with { Size = size, ShowGraphs = true, Opacity = 1 } });
            SensorPreferenceService.SetCompact(options with { Columns = columns, ShowMinMax = minMax, ShowHardwareName = hardware });
            var compact = Compact.CompactWindow.Open();
            compact.Rebuild();
            Settle(compact, waitLonger: true);
            Save(compact, folder, $"compact-{name}-{theme}.png", report);
            compact.Close();
            Settle(compact);
        }

        SettingsService.Update(settings => settings with { Compact = new CompactWindowSettings() });
        SensorPreferenceService.SetCompact(options);
    }

    /// <summary>The value icons of the tray: the two sensors of the samples and two more of other kinds (the short numbers of each kind).</summary>
    private static void RenderTrayValues(string folder, SnapshotReport report)
    {
        var snapshot = SensorHub.Current;
        var keys = SensorPreferenceService.TraySensors(snapshot.Catalog).Select(sensor => sensor.Key)
            .Concat(["demo/cpu/load/total", "demo/mainboard/superio/fan/cpu"]).Distinct().Take(SensorPreferenceService.MaxTraySensors);
        var icons = keys.Select(snapshot.Catalog.Find).OfType<Core.Models.SensorInfo>()
            .Select(sensor => (Tray.TrayValueIcon.ShortText(sensor.Kind, snapshot.ValueOf(sensor.Key) ?? double.NaN), Texts.ColorOf(sensor.Kind))).ToList();
        File.WriteAllBytes(Path.Combine(folder, "tray-values.png"), Tray.TrayValueIcon.StripPng(icons));
        report.Written.Add("tray-values.png");
    }

    /// <summary>The notification of an alert that fired (TRAY-04).</summary>
    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        // as App shows an alert of the samples (SampleData: "Grafikkarte über 83 °C")
        var toast = MatNotification.Show(F("Warnung: {0}", "Alert: {0}", T("Grafikkarte über 83 °C", "Graphics card above 83 °C")),
            T("GPU-Hotspot: 86 °C – GPU-Hotspot über 83 °C für 30 s", "GPU Hot Spot: 86 °C – GPU Hot Spot above 83 °C for 30 s"), isWarning: true);
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the green dot – and on macOS the template image.</summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            var name = $"tray-icon-{platform}.png";
            using var mark = Tray.TrayIcon.Mark(template);
            File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, MatState.Running, template));
            report.Written.Add(name);
        }
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    /// <summary>Lets the dispatcher run until work the UI started in the background is done (at most ten seconds).</summary>
    private static void Wait(Task task) => WaitUntil(() => task.IsCompleted);

    /// <summary>Lets the dispatcher run until <paramref name="done"/> holds (at most ten seconds).</summary>
    private static void WaitUntil(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        // "using" keeps the bitmap alive until Skia has encoded it (otherwise the finalizer may free its pixels mid-encode) and frees it right after
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>
    /// Pins clock, version and computer (its id, its summary, the demo desktop as the source without the polling thread, a sensor service that is
    /// not set up – never the service manager, registry or pipe of this machine) and keeps tokens, policies and autostart in memory.
    /// </summary>
    private static IDisposable Isolate()
    {
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        var serviceFacts = SensorServiceManager.FactsForTests;
        SensorServiceManager.FactsForTests = () => new SensorServiceFacts(ServiceRunState.NotInstalled, null, null, null, null, PawnIoOurs: false);
        ComputerService.UseComputerIdForTests(SampleData.DesktopId);
        AlertService.ResetForTests();
        SensorPreferenceService.ResetForTests();
        var demo = new DemoSensorSource(DemoComputer.Desktop);
        SystemInfoService.UseSummary(demo.Summary);
        SensorHub.UseSourceForTests(demo);
        return new Restore(() =>
        {
            SensorHub.Stop();
            SystemInfoService.UseSummary(null);
            SensorPreferenceService.ResetForTests();
            AlertService.ResetForTests();
            ComputerService.UseComputerIdForTests(null);
            SensorServiceManager.FactsForTests = serviceFacts;
            ProcessRunner.ForTests = null;
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "ThixSense --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
