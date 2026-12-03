using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using ThixSense.Pages;

[assembly: AvaloniaTestApplication(typeof(ThixSense.Tests.UiTestApp))]

namespace ThixSense.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a user would (the sections and their keys, the state of the sensors and a running log in the title bar, the
/// settings), every page in light and dark, the snapshot, the word mark, the version, the tray, the colours and the copies of MatDesktop and of
/// the MatCloud contract (set THIXSENSE_SCREENSHOTS to a folder to keep the screenshots; docs/images has the ones of the README, from the
/// snapshot command). The sensors are the demo desktop's, never real ones.
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXSENSE_SCREENSHOTS");

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            Assert.IsType<OverviewPage>(window.CurrentPage);
            Save(window, $"overview-{theme}");
            var pages = new (PhysicalKey Key, Type Page, string Name)[]
            {
                (PhysicalKey.Digit2, typeof(SensorsPage), "sensors"),
                (PhysicalKey.Digit3, typeof(SystemPage), "system"),
                (PhysicalKey.Digit4, typeof(LogsPage), "logs"),
                (PhysicalKey.Digit5, typeof(AlertsPage), "alerts"),
                (PhysicalKey.Digit6, typeof(DevicesPage), "devices"),
                (PhysicalKey.Comma, typeof(SettingsPage), "settings"),
                (PhysicalKey.Digit1, typeof(OverviewPage), "overview-again"),
            };
            foreach (var (key, page, name) in pages)
            {
                window.KeyPressQwerty(key, CommandModifier);
                Settle(window, waitLonger: true);
                Assert.IsType(page, window.CurrentPage);
                Save(window, $"{name}-{theme}");
            }

            // every page shows what it is for: the tiles, every sensor, the summary, the logs and alerts (none yet), the way to the cloud
            Assert.Equal(5, window.OverviewPage.HardwareTiles.Count);
            Assert.Equal(SensorHub.Current.Catalog.Sensors.Count, window.SensorsPage.Tree.Rows.Count);
            Assert.Contains("Prozessor", window.SystemPage.Summary.TabNames);
            Assert.Empty(window.LogsPage.Logs);
            Assert.Empty(window.AlertsPage.Rules);
            Assert.True(window.DevicesPage.IsConnectShown);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("In Arbeit", StringComparison.Ordinal) == true);

            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            Settle(window);
            Assert.True(window.IsSidebarCollapsed);
            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    [AvaloniaFact]
    public void The_title_bar_tells_the_sensors_or_the_running_log()
    {
        using var data = new TestData();
        SensorHub.UseSourceForTests(new NullSensorSource());
        SensorHub.PollOnceForTests();
        var window = Open();
        Assert.Equal("Keine Sensorquelle", window.StatusLine);

        var demo = data.UseDemo(ticks: 1, start: Start);
        SensorHub.PollOnceForTests();
        Settle(window);
        Assert.Equal($"{demo.Discover().Sensors.Count} Sensoren · Demo", window.StatusLine);

        AppClock.Pin(Start.AddSeconds(2));
        LogService.Start(new LogOptions { Name = "Test", IntervalMs = 1000 });
        AppClock.Pin(Start.AddSeconds(65));
        SensorHub.PollOnceForTests();
        Settle(window);
        Assert.Equal("Protokoll läuft · 01:03", window.StatusLine);
        LogService.Stop();
        Settle(window);
        Assert.EndsWith("Sensoren · Demo", window.StatusLine);
        window.Close();
    }

    [AvaloniaFact]
    public void The_title_bar_counts_the_hours_of_a_log_past_a_day()
    {
        Assert.Equal("01:05", MainWindow.ElapsedText(TimeSpan.FromSeconds(65)));
        Assert.Equal("1:02:05", MainWindow.ElapsedText(new TimeSpan(1, 2, 5)));
        Assert.Equal("26:00:00", MainWindow.ElapsedText(TimeSpan.FromHours(26)));
        Assert.Equal("100:30:00", MainWindow.ElapsedText(new TimeSpan(4, 4, 30, 0)));

        using var data = new TestData();
        data.UseDemo(ticks: 1, start: Start);
        var window = Open();
        LogService.Start(new LogOptions { Name = "Langzeit", IntervalMs = 60_000 });
        AppClock.Pin(Start.AddHours(26));
        SensorHub.PollOnceForTests();
        Settle(window);
        Assert.Equal("Protokoll läuft · 26:00:00", window.StatusLine);
        LogService.Stop();
        window.Close();
    }

    [AvaloniaFact]
    public void Log_Ordner_oeffnen_makes_the_folder_through_the_business_layer()
    {
        using var data = new TestData();
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        if (Directory.Exists(AppPaths.LogDirectory))
        {
            Directory.Delete(AppPaths.LogDirectory, recursive: true);
        }

        var window = Open();
        window.ShowSettings(SettingsPage.AdvancedTab);
        Settle(window);
        var row = window.SettingsPage.GetLogicalDescendantsNamed("LogFolderRow")!;
        var button = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(row).OfType<Button>().First();
        UiHarness.Click(button);
        Assert.Equal([AppPaths.LogDirectory], opened);
        Assert.True(Directory.Exists(AppPaths.LogDirectory));
        window.Close();
    }

    [AvaloniaFact]
    public void The_settings_have_their_tabs_and_change_the_unit_of_temperatures()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowSettings();
        Settle(window);
        var page = window.SettingsPage;
        var tabs = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(page).OfType<TabControl>().First();
        Assert.Equal(["Allgemein", "Kompaktansicht", OperatingSystem.IsMacOS() ? "Menüleiste" : "Infobereich", "Protokolle", "Sensoren", "Cloud", "Updates", "Erweitert"],
            tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));
        foreach (var (tab, item) in new[] { (SettingsPage.CompactTab, 1), (SettingsPage.TrayTab, 2), (SettingsPage.LogsTab, 3), (SettingsPage.SensorsTab, 4), (SettingsPage.AdvancedTab, 7) })
        {
            window.ShowSettings(tab);
            Settle(window);
            Assert.Equal(item, tabs.SelectedIndex);
            Save(window, $"settings-{tab}");
        }

        window.ShowSettings(SettingsPage.GeneralTab);
        Settle(window);

        var unit = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(page).OfType<ComboBox>()
            .First(box => Avalonia.Automation.AutomationProperties.GetName(box) == "Temperaturen in");
        unit.SelectedIndex = 1;
        Settle(window);
        Assert.Equal(TemperatureUnit.Fahrenheit, SettingsService.Get().TemperatureUnit);
        Assert.Equal("129 °F", SensorFormat.Value(SensorKind.Temperature, 54));

        // a locked configuration: the change is refused and the page shows the stored value again
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        window.ShowSettings();
        Settle(window);
        Assert.False(unit.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");

        // the pictures never ask this machine's sensor service: the snapshot pins its own facts (and gives the test's back afterwards)
        var askedMachine = false;
        Func<SensorServiceFacts> machine = () =>
        {
            askedMachine = true;
            return new SensorServiceFacts(Core.Sensors.Windows.Native.ServiceRunState.Running, null, null, "9.9.9", null, PawnIoOurs: false);
        };
        SensorServiceManager.FactsForTests = machine;
        SnapshotReport report;
        try
        {
            report = Snapshot.Render(folder);
        }
        finally
        {
            Assert.Same(machine, SensorServiceManager.FactsForTests);
            SensorServiceManager.FactsForTests = null;
        }

        Assert.False(askedMachine);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // 1x, the size the windows have on screen
        Assert.Equal((1180, 820), PictureSize(folder, "main-overview-dark.png"));
        Assert.Contains("main-sensors-light.png", report.Written);
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows.png"));

        // Clock, version, computer and the hub run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
        Assert.Null(SensorHub.Source);
    }

    [AvaloniaFact]
    public void The_word_mark_reads_ThixSense_in_the_title_bar_on_About_and_in_the_setup()
    {
        // "Thix" and the name in the accent: one word mark everywhere (no name of another app left over from a template)
        using var data = new TestData();
        var window = Open();
        Assert.Equal(["ThixSense"], WordMarks(window));
        window.ShowAbout();
        Settle(window);
        Assert.Equal(["ThixSense", "ThixSense"], WordMarks(window));
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            var setup = Setup.ThixSenseSetup.Create(false, false, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixSense", _ => Task.CompletedTask);
            setup.Show();
            Settle(setup);
            Assert.Equal(["ThixSense"], WordMarks(setup));
            setup.Close();
        }
    }

    [AvaloniaFact]
    public void The_word_mark_beside_the_logo_stays_through_theme_fold_window_state_hide_and_show_and_pages()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 2, start: Start);
        var previousTheme = Application.Current!.RequestedThemeVariant;
        var window = Open();
        var steps = new List<string>();
        void Check(string step)
        {
            Settle(window);
            var mark = TitleWordMark(window);
            steps.Add($"{step}: {(mark is { IsEffectivelyVisible: true, Bounds.Width: > 0 } ? "visible" : "hidden")}");
        }

        try
        {
            Check("start");
            App.ApplyTheme(ThemeChoice.Dark);
            Check("dark");
            App.ApplyTheme(ThemeChoice.Light);
            Check("light");
            window.ToggleSidebar();
            Settle(window);
            window.ToggleSidebar();
            Check("folded and opened");
            window.WindowState = WindowState.Maximized;
            Check("maximised");
            window.WindowState = WindowState.Minimized;
            Settle(window);
            window.WindowState = WindowState.Maximized;
            Check("minimised and restored");
            window.WindowState = WindowState.Normal;
            Check("normal");
            window.Hide();
            Settle(window);
            window.ShowFromTray();
            Check("hidden and shown");
            Compact.CompactWindow.Toggle();
            Settle(window);
            Compact.CompactWindow.Toggle();
            window.ShowFromTray();
            Check("compact view and back");
            window.ShowSensors();
            window.ShowSettings();
            window.ShowAbout();
            Check("pages");
            App.ApplyTheme(ThemeChoice.System);
            Check("system");

            // Folded, the title bar keeps only the logo, also through a change of the window state (on macOS the name stays beside the traffic lights).
            window.ToggleSidebar();
            window.WindowState = WindowState.Maximized;
            Settle(window);
            window.WindowState = WindowState.Normal;
            Settle(window);
            Assert.Equal(OperatingSystem.IsMacOS(), TitleWordMark(window)!.IsEffectivelyVisible);
            window.ToggleSidebar();
            Check("opened again");
        }
        finally
        {
            Compact.CompactWindow.CloseCurrent();
            Application.Current.RequestedThemeVariant = previousTheme;
            window.IsExiting = true;
            window.Close();
        }

        Assert.All(steps, step => Assert.EndsWith(": visible", step));
    }

    /// <summary>The word mark in the title bar of the main window (hidden or not).</summary>
    private static TextBlock? TitleWordMark(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<MatTitleBar>().Single()
            .GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Thix");

    /// <summary>The texts of the word marks of a window: text blocks whose first run is "Thix".</summary>
    private static List<string> WordMarks(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>()
            .Where(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Thix")
            .Select(text => string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)))
            .ToList();

    [AvaloniaFact]
    public void The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        using var data = new TestData();
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        probe.Close();

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20 });
        var window = Open(900, 600);
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((900d, 600d), (window.Width, window.Height));

        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1000;
        Settle(window);
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1000d, 600d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        window.Close();

        // on a screen that is gone: maximised again, its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new AppSettings();
        var height = Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling);
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(defaults.WindowWidth * screen.Scaling)) / 2), normal.Position.X);
        again.Close();
        normal.Close();
    }

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        Assert.Equal(expected, window.Sidebar.VersionText);
        window.VersionButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.ThixSenseSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixSense", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 1, start: Start);
        using var tray = new Tray.TrayIcon(App.Instance);
        var roles = tray.Menu.Build().Select(entry => entry.Role).ToList();

        // TRAY-01: name and version, the state, Open, ThixSense's own items (no favourites yet: the compact view and the log), Settings and the
        // log folder, Quit last; no Uninstall.
        Assert.Equal(
            [MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator, MatTrayRole.Own, MatTrayRole.Own,
                MatTrayRole.Separator, MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator, MatTrayRole.Quit],
            roles);
        var entries = tray.Menu.Build();
        Assert.Equal($"ThixSense {AppInfo.Version}", entries[0].Text);
        Assert.Equal("ThixSense öffnen", entries[3].Text);
        Assert.Equal(["Kompaktansicht", "Protokoll starten"], entries.Where(entry => entry.Role == MatTrayRole.Own).Select(entry => entry.Text));
        Assert.Equal(MatState.Running, Tray.TrayIcon.State);
        Assert.Equal("Beenden", entries[^1].Text);

        // An update waiting adds "Update installieren …" before the separator above Quit.
        tray.SetUpdateAvailable(true);
        Assert.Equal(MatTrayRole.InstallUpdate, tray.Menu.Build()[^3].Role);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour of the chrome comes from MatDesktop's theme; the one value ThixSense gives is its accent (App.Accent).
        var source = Path.Combine(Repository.Root, "src", "ThixSense");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
        Assert.Equal("#E11D48", App.Accent);
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (node tools/matdesktop-copy.js src/ThixSense there) and never edited here: every
        // file matches the hash its manifest names.
        var folder = Path.Combine(Repository.Root, "src", "ThixSense", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        // The contract of MatCloud is copied from there (node ../MatCloud/tools/contract-copy.js src/ThixSense.Core) and never edited here:
        // every file matches the hash its manifest names (SHA-256 of the text with LF line ends, the header line included), and the folder
        // has no file the manifest does not name.
        var folder = Path.Combine(Repository.Root, "src", "ThixSense.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.StartsWith("// MatCloud.Contract ", text);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatCloud/{file} was changed: copy the contract again from MatCloud instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Order(), present.Order());

        // ThixSense is the app "sense" of the contract
        Assert.Equal("ThixSense", MatCloud.Contract.CloudApps.Find(MatCloud.Contract.CloudApps.Sense)?.Name);
    }

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var codec = SkiaSharp.SKCodec.Create(Path.Combine(folder, name));
        return (codec.Info.Width, codec.Info.Height);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1180, double height = 820)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    private static void Settle(Window window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
