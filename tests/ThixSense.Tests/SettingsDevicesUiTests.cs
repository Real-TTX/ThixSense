using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using ThixSense.Dialogs;
using ThixSense.Pages;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

namespace ThixSense.Tests;

/// <summary>
/// The settings of the sensors (interval, history, the compact view, the tray, the logs, the source and the sensor service – the Windows parts only
/// on Windows), the page System with its tabs and the report, and the page Geräte with the computers of the account that came through
/// <see cref="FakeCloud"/>: this one first, the MacBook with its values, its detail and "Entfernen".
/// </summary>
public sealed class SettingsDevicesUiTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    public SettingsDevicesUiTests()
    {
        ConfirmDialog.AnswerForTests = _ => true;
    }

    public void Dispose()
    {
        ConfirmDialog.AnswerForTests = null;
        AppInfo.Pin(null);
    }

    [AvaloniaFact]
    public void The_settings_of_the_sensors_change_what_the_pages_and_the_compact_view_show()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        var window = Open();
        window.ShowSettings();
        Settle(window);
        var page = window.SettingsPage;
        var tabs = page.GetVisualDescendants().OfType<TabControl>().First();
        Assert.Equal(["Allgemein", "Kompaktansicht", OperatingSystem.IsMacOS() ? "Menüleiste" : "Infobereich", "Protokolle", "Sensoren", "Cloud", "Updates", "Erweitert"],
            tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));

        // Allgemein: the interval, the history and the compact view at the start
        Choose(page, "Abfrageintervall", "500 ms");
        Choose(page, "Verlauf", "30 Minuten");
        Toggle(page, "Kompaktansicht beim Start", true);
        var settings = SettingsService.Get();
        Assert.Equal((500, 30, true), (settings.PollingIntervalMs, settings.HistoryMinutes, settings.OpenCompactAtStart));
        Assert.Equal(TimeSpan.FromMilliseconds(500), SensorHub.Interval);

        // °F: the table shows Fahrenheit at once
        Choose(page, "Temperaturen in", "Grad Fahrenheit (°F)");
        window.ShowSensors();
        Settle(window, waitLonger: true);
        Assert.EndsWith("°F", window.SensorsPage.Tree.RowOf("demo/cpu/temperature/package")!.CurrentText);
        window.ShowSettings(SettingsPage.CompactTab);
        Settle(window);

        // Kompaktansicht: what the window shows
        Choose(page, "Spalten der Kompaktansicht", "3 Spalten");
        Choose(page, "Größe der Kompaktansicht", "Klein");
        Toggle(page, "Hardware zeigen", true);
        Toggle(page, "Immer im Vordergrund", false);
        Assert.Equal((3, true), (SensorPreferenceService.Get().Compact.Columns, SensorPreferenceService.Get().Compact.ShowHardwareName));
        Assert.Equal((CompactSize.Small, false), (SettingsService.Get().Compact.Size, SettingsService.Get().Compact.AlwaysOnTop));

        // Infobereich: a sensor added and taken out again, at most four
        window.ShowSettings(SettingsPage.TrayTab);
        Settle(window);
        var add = Named<ComboBox>(page, "Sensor für den Infobereich");
        add.SelectedItem = "AMD Ryzen 9 7950X › CPU gesamt";
        Click(page.GetVisualDescendants().OfType<Button>().First(button => button.Name == "TrayAddButton"));
        Settle(window);
        Assert.True(SensorPreferenceService.Of("demo/cpu/load/total").ShowInTray);
        Click(Named<Button>(page, "CPU gesamt aus dem Infobereich nehmen"));
        Settle(window);
        Assert.False(SensorPreferenceService.Of("demo/cpu/load/total").ShowInTray);
        Toggle(page, "Werte als Symbole", true);
        Assert.True(SettingsService.Get().Tray.ShowValueIcons);

        // Protokolle: a folder that is no full path is refused at its field; a full one is taken
        window.ShowSettings(SettingsPage.LogsTab);
        Settle(window);
        page.ChangeLogFolder("sensor-logs");
        Settle(window);
        Assert.Equal("Bitte einen vollständigen Ordnerpfad angeben.", ErrorAt(page, "LogFolder"));
        var folder = Path.Combine(data.Folder, "Protokolle");
        page.ChangeLogFolder(folder);
        Settle(window);
        Assert.Equal(folder, SettingsService.SensorLogFolder());
        Choose(page, "Intervall neuer Protokolle", "5 s");
        Choose(page, "Größenlimit", "1.000 MB");
        Toggle(page, "Dezimalkomma", false);
        Assert.Equal((5000, 1000, false), (SettingsService.Get().Logging.IntervalMs, SettingsService.Get().Logging.MaxFileMegabytes, SettingsService.Get().Logging.DecimalComma));

        // Sensoren: the source; on Windows the sensor service (no UAC in a test: the job answers, the page shows its error), on macOS the note
        window.ShowSettings(SettingsPage.SensorsTab);
        Settle(window, waitLonger: true);
        Assert.Equal("Demo", page.SourceFactsView.ValueOf("Quelle"));
        Assert.Equal("Alle Sensoren", page.SourceFactsView.ValueOf("Zustand"));
        var servicePanel = page.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(panel => panel.Name == "ServicePanel");
        var macNote = page.GetLogicalDescendantsNamed("MacServiceNote");
        Assert.Equal(OperatingSystem.IsWindows(), servicePanel?.IsVisible == true);
        Assert.Equal(OperatingSystem.IsMacOS(), macNote?.IsVisible == true);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(page.ServiceStatus);
            Save(window, "settings-sensors");
        }

        window.Close();
    }

    [AvaloniaFact]
    public void The_overview_shows_only_the_hardware_there_is_and_says_when_the_source_reads_less()
    {
        using var data = new TestData();
        SensorHub.UseSourceForTests(new LimitedSource());
        AppClock.Pin(Start);
        SensorHub.PollOnceForTests();
        var window = Open();
        Settle(window, waitLonger: true);
        var page = window.OverviewPage;
        Assert.Equal(["Prozessor", "Arbeitsspeicher"], page.HardwareTiles.Select(tile => tile.Label));
        Assert.Equal([("12 %", "Auslastung")], page.HardwareTiles[0].Figures);
        Assert.True(page.Message.IsVisible);
        Assert.Contains("Sensordienst", page.Message.Text);
        Save(window, "overview-limited");

        // the hint leads to the settings of the sensors
        Click(page.Message.ActionButton);
        Settle(window);
        Assert.IsType<SettingsPage>(window.CurrentPage);
        var tabs = window.SettingsPage.GetVisualDescendants().OfType<TabControl>().First();
        Assert.Equal("Sensoren", (tabs.SelectedItem as TabItem)?.Header);
        Assert.Equal("Eingeschränkt", window.SettingsPage.SourceFactsView.ValueOf("Zustand"));
        window.Close();
    }

    [AvaloniaFact]
    public void The_system_page_shows_the_summary_in_tabs_and_saves_the_report()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowSystem();
        Settle(window, waitLonger: true);
        var page = window.SystemPage;
        Assert.Equal(["Übersicht", "Prozessor", "Grafik", "Speicher", "Mainboard", "Laufwerke", "Netzwerk", "Betriebssystem"], page.Summary.TabNames);
        Assert.Contains(page.Summary.FactsOf(SummaryView.CpuTab), fact => fact.Label == "Kerne" && fact.Value == "16");
        Assert.Contains(page.Summary.FactsOf(SummaryView.MemoryTab), fact => fact.Label == "Teilenummer");
        Assert.Contains(page.Summary.FactsOf(SummaryView.MemoryTab), fact => fact.Label == "Ranks" && fact.Value == "2 (Dual Rank)");
        Assert.Contains(page.Summary.FactsOf(SummaryView.MemoryTab), fact => fact.Label == "Steckplätze" && fact.Value == "2 von 4 belegt");

        var target = Path.Combine(data.Folder, "bericht.txt");
        Assert.True(page.SaveTo(target));
        Assert.Contains("AMD Ryzen 9 7950X", File.ReadAllText(target));
        Assert.False(page.SaveTo("bericht.txt"));
        Assert.Equal("Bitte einen vollständigen Dateipfad angeben.", page.Message.Text);

        // the MacBook: a battery, no mainboard
        SystemInfoService.UseSummary(new DemoSensorSource(DemoComputer.MacBook).Summary);
        page.Refresh();
        Settle(window);
        Assert.Contains("Akku", page.Summary.TabNames);
        Assert.Contains(page.Summary.FactsOf(SummaryView.BatteryTab), fact => fact.Label == "Ladezyklen");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_devices_show_the_computers_of_the_account_that_came_through_the_cloud()
    {
        using var data = new TestData();
        var cloud = new FakeCloud();
        CloudClient.HandlerForTests = () => cloud;

        // the MacBook shares its status first (its own data folder, id and sensors)
        var macbook = new Device(Path.Combine(data.Folder, "macbook"), "ANNAS-MACBOOK", SampleData.MacBookId);
        macbook.Use();
        SystemInfoService.UseSummary(new DemoSensorSource(DemoComputer.MacBook).Summary);
        data.UseDemo(DemoComputer.MacBook, ticks: 2, start: Start);
        await macbook.ConnectAsync();
        Assert.True(ComputerService.ShareNow());
        await macbook.SyncAsync();

        // this computer: not connected – the page leads to the sign-in
        var desktop = new Device(Path.Combine(data.Folder, "desktop"), "ANNA-PC", SampleData.DesktopId);
        desktop.Use();
        SystemInfoService.UseSummary(new DemoSensorSource(DemoComputer.Desktop).Summary);
        data.UseDemo(DemoComputer.Desktop, ticks: 2, start: Start);
        var window = Open();
        window.ShowDevices();
        Settle(window);
        Assert.True(window.DevicesPage.IsConnectShown);
        Click(window.DevicesPage.ConnectButton);
        Settle(window);
        Assert.IsType<SettingsPage>(window.CurrentPage);

        // connected and synced: this computer first with its values now, then the MacBook as it shared them
        await desktop.ConnectAsync();
        await desktop.SyncAsync();
        window.ShowDevices();
        Settle(window, waitLonger: true);
        var page = window.DevicesPage;
        Assert.False(page.IsConnectShown);
        Assert.Equal(["ANNA-PC", "ANNAS-MACBOOK"], page.Computers.Select(computer => computer.Name));
        Assert.True(page.Computers[1].Values.ContainsKey(SensorRole.BatteryCharge));
        Save(window, "devices");

        // "Jetzt teilen" writes this computer's status
        Click(page.ShareButton);
        Settle(window);
        Assert.Equal(InfoSeverity.Success, page.Message.Severity);
        Assert.NotNull(ComputerService.Get(SampleData.DesktopId));

        // the detail: tiles, the tabs of the summary (with its battery), and "Entfernen"
        page.Table.SelectedItem = page.Computers[1];
        Click(page.OpenButton);
        Settle(window, waitLonger: true);
        var detail = page.Detail;
        Assert.Equal("ANNAS-MACBOOK", detail.Entry!.Name);
        Assert.Contains("Akku", detail.Summary.TabNames);
        Assert.Contains(detail.Tiles, tile => tile.Label == "Akku");
        Assert.True(detail.RemoveButton.IsVisible);
        Save(window, "device");
        Click(detail.RemoveButton);
        Settle(window);
        Assert.Null(ComputerService.Get(SampleData.MacBookId));
        Assert.Equal(["ANNA-PC"], page.Computers.Select(computer => computer.Name));
        Assert.StartsWith("„ANNAS-MACBOOK“ ist entfernt", page.Message.Text);

        // this computer cannot be removed from here
        page.ShowDetail(page.Computers[0]);
        Settle(window);
        Assert.False(detail.RemoveButton.IsVisible);
        window.Close();
        SyncService.Stop();
    }

    /// <summary>Chooses an entry of a choice of the page by the choice's name for screen readers.</summary>
    private static void Choose(Control page, string name, string entry)
    {
        var box = Named<ComboBox>(page, name);
        var index = box.Items.Cast<object>().Select(item => item is ComboBoxItem { Content: string content } ? content : item as string).ToList().IndexOf(entry);
        Assert.True(index >= 0, $"{name}: no entry {entry}");
        box.SelectedIndex = index;
        Dispatcher();
    }

    private static void Toggle(Control page, string name, bool on)
    {
        Named<ToggleSwitch>(page, name).IsChecked = on;
        Dispatcher();
    }

    private static T Named<T>(Control page, string name)
        where T : Control =>
        page.GetLogicalDescendants().OfType<T>().First(control => Avalonia.Automation.AutomationProperties.GetName(control) == name);

    private static void Dispatcher() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    /// <summary>A source that reads less than everything (Windows without the sensor service): a CPU load and the memory.</summary>
    private sealed class LimitedSource : ISensorSource
    {
        public SourceStatus Status { get; } = new("Windows", SourceState.Limited, "Ohne Sensordienst fehlen Temperaturen und Spannungen.",
            "Richte den Sensordienst ein (Einstellungen › Sensoren).");

        public SensorCatalog Discover() => new(
            [new HardwareInfo("cpu", "Prozessor X", HardwareKind.Cpu), new HardwareInfo("memory", "Arbeitsspeicher", HardwareKind.Memory)],
            [new SensorInfo("cpu/load", "cpu", "CPU gesamt", SensorKind.Load, SensorRole.CpuLoad), new SensorInfo("memory/load", "memory", "Speicher", SensorKind.Load, SensorRole.MemoryLoad)],
            1);

        public bool Poll(IDictionary<string, double> values)
        {
            values["cpu/load"] = 12;
            values["memory/load"] = 40;
            return true;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>One computer of the account: its own data folder, name and id (as in SyncTests).</summary>
    private sealed class Device(string folder, string name, Guid id)
    {
        public void Use()
        {
            SyncService.Stop();
            SenseStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
            ComputerService.UseComputerIdForTests(id);
            AlertService.ResetForTests();
            SensorPreferenceService.ResetForTests();
        }

        public async Task ConnectAsync()
        {
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop();
        }

        public async Task SyncAsync() => await SyncService.SyncOnceAsync();
    }
}

/// <summary>Finds a named control among the logical descendants (also on a tab that is not shown).</summary>
internal static class LogicalNames
{
    public static Control? GetLogicalDescendantsNamed(this Control root, string name) =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<Control>().FirstOrDefault(control => control.Name == name);
}
