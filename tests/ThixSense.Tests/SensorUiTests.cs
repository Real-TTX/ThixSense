using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using ThixSense.Pages;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

namespace ThixSense.Tests;

/// <summary>
/// The page Sensoren driven by keyboard and mouse on the demo desktop: search and filters, a favourite by its star, hide and show again, rename,
/// "im Infobereich", copy, the statistics reset, the tight rows and folded groups remembered, the detail of a sensor with its chart and tabs –
/// and a table of 300 sensors at four ticks a second that builds its rows once and updates only the rows on screen.
/// </summary>
public sealed class SensorUiTests
{
    [AvaloniaFact]
    public void The_sensor_table_searches_filters_and_changes_the_preferences_of_a_row()
    {
        using var data = new TestData();
        var demo = data.UseDemo(ticks: 5, start: Start);
        var catalog = demo.Discover();
        var window = Open();
        window.KeyPressQwerty(PhysicalKey.Digit2, CommandModifier);
        Settle(window, waitLonger: true);
        var page = Assert.IsType<SensorsPage>(window.CurrentPage);
        var tree = page.Tree;
        Assert.Equal(catalog.Sensors.Count, tree.Rows.Count);
        Assert.Equal($"{catalog.Sensors.Count} Sensoren", page.CountText);
        Assert.All(tree.Rows.Take(10), row => Assert.NotEqual("–", row.CurrentText));

        // the search: typed like a person does
        Type(window, page.Toolbar.Search, "Hotspot");
        Settle(window);
        var hotspot = Assert.Single(tree.Rows);
        Assert.Equal("GPU-Hotspot", hotspot.NameText);
        Assert.StartsWith("1 von", page.CountText);
        Type(window, page.Toolbar.Search, "");
        Settle(window);

        // the filters: hardware, then kind
        page.HardwareFilter.SelectedItem = "NVIDIA GeForce RTX 4080";
        Settle(window);
        Assert.All(tree.Rows, row => Assert.Equal("demo/gpu", row.Sensor.HardwareKey));
        page.KindFilter.SelectedItem = SensorFormat.KindName(SensorKind.Temperature);
        Settle(window);
        Assert.Equal(["GPU-Kern", "GPU-Hotspot", "GPU-Speicher"], tree.Rows.Select(row => row.NameText));
        page.HardwareFilter.SelectedIndex = 0;
        page.KindFilter.SelectedIndex = 0;
        Settle(window);
        Assert.Equal(catalog.Sensors.Count, tree.Rows.Count);

        // a favourite by its star; "Nur Favoriten" shows only it
        const string ccd1 = "demo/cpu/temperature/ccd1";
        Click(tree.RowOf(ccd1)!.StarButton);
        Settle(window);
        Assert.True(SensorPreferenceService.Of(ccd1).IsFavorite);
        Assert.True(tree.RowOf(ccd1)!.IsFavorite);
        page.OnlyFavorites.IsChecked = true;
        Settle(window);
        Assert.Equal([ccd1], tree.Rows.Select(row => row.Sensor.Key));
        page.OnlyFavorites.IsChecked = false;
        Settle(window);

        // hidden through the row's menu: gone from the table, back with "Ausgeblendete zeigen", and "Rückgängig" shows it again
        const string ccd2 = "demo/cpu/temperature/ccd2";
        Item(tree.MenuFor(catalog.Find(ccd2)!), "Ausblenden").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(window);
        Assert.True(SensorPreferenceService.Of(ccd2).IsHidden);
        Assert.Null(tree.RowOf(ccd2));
        Assert.EndsWith("1 ausgeblendet", page.CountText);
        page.ShowHidden.IsChecked = true;
        Settle(window);
        Assert.NotNull(tree.RowOf(ccd2));
        page.ShowHidden.IsChecked = false;
        Click(page.Message.ActionButton);
        Settle(window);
        Assert.False(SensorPreferenceService.Of(ccd2).IsHidden);
        Assert.NotNull(tree.RowOf(ccd2));

        // "im Infobereich" through the menu
        Item(tree.MenuFor(catalog.Find(ccd2)!), "Im Infobereich").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(window);
        Assert.True(SensorPreferenceService.Of(ccd2).ShowInTray);
        Assert.Equal("Nicht mehr im Infobereich", Item(tree.MenuFor(catalog.Find(ccd2)!), "Nicht mehr").Header);

        // rename with the keyboard: the row has the focus, F2 opens the name field, Enter saves, Esc goes back
        tree.FocusRow(ccd1);
        tree.Focus();
        window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        Settle(window);
        Assert.True(page.IsDetailShown);
        Assert.Equal(SensorDetailView.SettingsTab, (page.Detail.Tabs.SelectedItem as TabItem)?.Header);
        Type(window, page.Detail.NameBox, "Chiplet 1");
        Click(page.Detail.SaveButton);
        Settle(window);
        Assert.Equal("Chiplet 1", SensorPreferenceService.Of(ccd1).CustomName);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle(window);
        Assert.False(page.IsDetailShown);
        Assert.Equal("Chiplet 1", tree.RowOf(ccd1)!.NameText);

        // a name too long is shown at its field
        page.ShowDetail(ccd1, SensorDetailView.SettingsTab);
        Settle(window);
        page.Detail.NameBox.Text = new string('x', SensorPreferenceService.MaxCustomNameLength + 1);
        Assert.False(page.Detail.Save());
        Settle(window);
        Assert.StartsWith("Der Name ist zu lang", ErrorAt(page.Detail, nameof(SensorPreference.CustomName)));
        page.ShowList();

        // copy: the row's values in words
        Assert.Matches(@"^AMD Ryzen 9 7950X › Chiplet 1: \d+ °C \(Min\. \d+ °C, Max\. \d+ °C, Ø \d+ °C\)$", SensorsPage.CopyText(catalog.Find(ccd1)!));
        Save(window, "sensors-favourite-hidden");
        window.Close();
    }

    [AvaloniaFact]
    public void Reset_statistics_the_tight_rows_and_the_folded_groups_are_kept()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 40, start: Start);
        var window = Open();
        window.ShowSensors();
        Settle(window, waitLonger: true);
        var page = window.SensorsPage;
        var row = page.Tree.RowOf("demo/cpu/power/package")!;
        Assert.NotEqual(row.MinimumText, row.MaximumText);

        // "Statistik zurücksetzen": minimum, maximum and average start anew at the current value
        Click(page.ResetButton);
        Settle(window);
        var stats = SensorHub.Current.StatsOf("demo/cpu/power/package")!.Value;
        Assert.Equal((stats.Current, stats.Current, 1L), (stats.Minimum, stats.Maximum, stats.Count));
        Assert.Equal(row.CurrentText, row.MinimumText);
        Assert.Equal(row.CurrentText, row.MaximumText);
        Assert.Equal(InfoSeverity.Success, page.Message.Severity);

        // the tight rows (HWiNFO's density) and a folded group, remembered for the next window
        page.CompactDensity.IsChecked = true;
        Settle(window);
        Assert.True(page.Tree.IsCompactDensity);
        Assert.True(page.Tree.Rows[0].Height < 30);
        var gpu = page.Tree.Groups.First(group => group.Hardware.Key == "demo/gpu");
        gpu.BringIntoView();
        Settle(window, waitLonger: true);
        ClickWithMouse(window, gpu);
        Settle(window);
        Assert.True(gpu.IsCollapsed);
        Assert.All(gpu.Rows, gpuRow => Assert.False(gpuRow.IsVisible));
        Assert.Contains("demo/gpu", SettingsService.Get().SensorTable.CollapsedHardware);
        Assert.True(SettingsService.Get().SensorTable.IsCompact);
        Save(window, "sensors-compact-folded");
        window.Close();

        var again = Open();
        again.ShowSensors();
        Settle(again, waitLonger: true);
        Assert.True(again.SensorsPage.CompactDensity.IsChecked);
        Assert.True(again.SensorsPage.Tree.Groups.First(group => group.Hardware.Key == "demo/gpu").IsCollapsed);

        // folding the mainboard folds the SuperIO chip on it
        var board = again.SensorsPage.Tree.Groups.First(group => group.Hardware.Key == "demo/mainboard");
        again.SensorsPage.Tree.ToggleGroup(board.Hardware.Key);
        Settle(again);
        Assert.False(again.SensorsPage.Tree.Groups.First(group => group.Hardware.Key == "demo/mainboard/superio").IsVisible);
        again.Close();
    }

    [AvaloniaFact]
    public void A_click_opens_the_sensor_with_its_history_chart_and_its_tabs()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 60, start: Start);
        var window = Open();
        window.ShowSensors();
        Settle(window, waitLonger: true);
        var page = window.SensorsPage;
        const string key = "demo/cpu/load/total";

        // a click on the row (the mouse, not its star)
        var row = page.Tree.RowOf(key)!;
        row.BringIntoView();
        Settle(window);
        ClickWithMouse(window, row.Sparkline);
        Settle(window, waitLonger: true);
        Assert.True(page.IsDetailShown);
        var detail = page.Detail;
        Assert.Equal(key, detail.Sensor!.Key);
        Assert.EndsWith("%", detail.CurrentText);
        var series = Assert.Single(detail.Chart.Series);
        Assert.Equal(60, series.Values.Count);
        Assert.Equal((0d, 100d), (detail.Chart.Floor!.Value, detail.Chart.Ceiling!.Value));
        Assert.Equal(SensorHub.HistoryWindow, detail.Chart.ShownRange.End - detail.Chart.ShownRange.Start);
        Assert.False(detail.SaveButton.IsVisible);
        Save(window, "sensor-detail");

        // the detail follows the hub
        Tick(count: 2);
        Settle(window);
        Assert.Equal(62, detail.Chart.Series[0].Values.Count);

        // Einstellungen: favourite and tray, saved
        detail.SelectTab(SensorDetailView.SettingsTab);
        Settle(window);
        Assert.True(detail.SaveButton.IsVisible);
        detail.FavoriteBox.IsChecked = true;
        detail.TrayBox.IsChecked = true;
        Click(detail.SaveButton);
        Assert.Equal((true, true), (SensorPreferenceService.Of(key).IsFavorite, SensorPreferenceService.Of(key).ShowInTray));

        // Warnungen: none yet; "Warnung anlegen" opens the form of a rule for this sensor
        detail.SelectTab(SensorDetailView.AlertsTab);
        Settle(window);
        Assert.Empty(detail.Rules.Items);
        Click(detail.AlertButton);
        Settle(window);
        Assert.IsType<AlertsPage>(window.CurrentPage);
        Assert.Equal("CPU gesamt zu hoch", window.AlertsPage.Form.NameBox.Text);
        Assert.True(window.AlertsPage.Form.BySensor.IsChecked);
        Assert.Equal("AMD Ryzen 9 7950X › CPU gesamt", window.AlertsPage.Form.SensorBox.SelectedItem);
        Assert.Equal("%", window.AlertsPage.Form.UnitText);
        Click(window.AlertsPage.Form.SaveButton);
        Settle(window);

        // the rule is on the sensor's tab now
        window.ShowSensor(key, SensorDetailView.AlertsTab);
        Settle(window);
        Assert.Single(page.Detail.Rules.Items);
        Assert.StartsWith(SensorDetailView.AlertsTab + " (1)", (page.Detail.Tabs.SelectedItem as TabItem)?.Header as string);
        window.Close();
    }

    [AvaloniaFact]
    public void The_table_of_300_sensors_at_four_ticks_a_second_builds_its_rows_once_and_updates_only_those_on_screen()
    {
        using var data = new TestData();
        SettingsService.Update(settings => settings with { PollingIntervalMs = 250 });
        var source = new ManySensorsSource(300);
        SensorHub.UseSourceForTests(source);
        AppClock.Pin(Start);
        SensorHub.PollOnceForTests();
        var window = Open();
        window.ShowSensors();
        Settle(window, waitLonger: true);
        var page = window.SensorsPage;
        var tree = page.Tree;
        Assert.Equal(300, tree.Rows.Count);
        var builds = tree.BuildCount;
        var updates = page.Follower.Updates;

        // ten seconds at four ticks a second, the UI settling after each tick
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var tick = 0; tick < 40; tick++)
        {
            Tick(0.25);
            Settle(window);
        }

        watch.Stop();
        Assert.Equal(builds, tree.BuildCount);
        Assert.InRange(tree.LastUpdatedRows, 1, 60);
        Assert.Equal(40, page.Follower.Updates - updates);
        var first = tree.Rows[0];
        Assert.Equal(SensorFormat.ValueScaled(SensorKind.Temperature, SensorHub.Current.ValueOf(first.Sensor.Key)!.Value,
            Math.Max(SensorHub.Current.StatsOf(first.Sensor.Key)!.Value.Maximum, -SensorHub.Current.StatsOf(first.Sensor.Key)!.Value.Minimum)), first.CurrentText);

        // a row off screen catches up when it is scrolled into view
        var last = tree.Rows[^1];
        Assert.True(last.IsDirty);
        last.BringIntoView();
        Settle(window, waitLonger: true);
        Assert.False(last.IsDirty);

        // ticks that come faster than the UI: one update takes them all up
        updates = page.Follower.Updates;
        Tick(0.25, count: 10);
        Settle(window);
        Assert.Equal(1, page.Follower.Updates - updates);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"40 ticks took {watch.Elapsed}");
        window.Close();
    }

    [Fact]
    public void A_row_of_values_shares_its_unit()
    {
        using var data = new TestData();
        Assert.Equal("0,2 MB/s", SensorFormat.ValueScaled(SensorKind.Throughput, 189 * 1024, 258 * 1024 * 1024));
        Assert.Equal("258 MB/s", SensorFormat.ValueScaled(SensorKind.Throughput, 258 * 1024 * 1024, 258 * 1024 * 1024));
        Assert.Equal("512 B/s", SensorFormat.ValueScaled(SensorKind.Throughput, 512, 900));
        Assert.Equal("0,50 TB", SensorFormat.ValueScaled(SensorKind.Data, 512, 2048));
        Assert.Equal("512,0 GB", SensorFormat.ValueScaled(SensorKind.Data, 512, 1000));
        Assert.Equal("54 °C", SensorFormat.ValueScaled(SensorKind.Temperature, 54, 90));
        SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Fahrenheit });
        Assert.Equal("129 °F", SensorFormat.ValueScaled(SensorKind.Temperature, 54, 90));
        Assert.Equal("–", SensorFormat.ValueScaled(SensorKind.Power, double.NaN, 1));
    }

    [Fact]
    public void Axis_labels_write_every_tick_exactly()
    {
        // 38 to 47 °C: steps of 2,5 – the ticks read 37,5 · 40 · 42,5, not 38 · 40 · 43
        var (first, last, step) = ChartPaint.NiceRange(38, 47);
        Assert.Equal(2.5, step);
        Assert.Equal(["37,5", "40,0", "42,5", "45,0", "47,5"], Enumerable.Range(0, (int)Math.Round((last - first) / step) + 1).Select(index => ChartPaint.AxisNumber(first + index * step, step)));
        Assert.Equal("0,75", ChartPaint.AxisNumber(0.75, 0.25));
        Assert.Equal("1.250", ChartPaint.AxisNumber(1250, 250));
        Assert.Equal("0,5", ChartPaint.AxisNumber(0.5, 0.5));
        Assert.Equal("−20", ChartPaint.AxisNumber(-20, 10));
        Assert.Equal((1, 2, 0, 3), (ChartPaint.AxisDecimals(2.5), ChartPaint.AxisDecimals(0.25), ChartPaint.AxisDecimals(1000), ChartPaint.AxisDecimals(0.0005)));
    }

    [AvaloniaFact]
    public void The_numbers_of_a_tile_have_figures_of_equal_width()
    {
        // the favourites of the overview change every second: proportional digits (San Francisco on a Mac) would make them jitter
        var tile = new StatTile("sun", "CPU", compact: true) { Value = "47 °C", Detail = "Min 38 °C  ·  Max 71 °C" };
        var texts = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(tile).OfType<TextBlock>()
            .Where(text => text.Text is "47 °C" or "Min 38 °C  ·  Max 71 °C").ToList();
        Assert.Equal(2, texts.Count);
        Assert.All(texts, text => Assert.Equal(Ui.TabularFigures, text.FontFeatures));
    }

    /// <summary>A source with many sensors (temperatures that move with the time) on ten pieces of hardware.</summary>
    private sealed class ManySensorsSource(int count) : ISensorSource
    {
        private SensorCatalog? _catalog;

        public SourceStatus Status { get; } = new("Viele", SourceState.Full, "300 Sensoren");

        public SensorCatalog Discover() => _catalog ??= new SensorCatalog(
            Enumerable.Range(0, 10).Select(index => new HardwareInfo($"many/{index}", $"Hardware {index + 1}", HardwareKind.Controller)).ToList(),
            Enumerable.Range(0, count).Select(index => new SensorInfo($"many/{index % 10}/t{index}", $"many/{index % 10}", $"Temperatur {index + 1}",
                SensorKind.Temperature, Order: index)).OrderBy(sensor => sensor.HardwareKey).ThenBy(sensor => sensor.Order).ToList(),
            1);

        public bool Poll(IDictionary<string, double> values)
        {
            var seconds = (AppClock.UtcNow - Start).TotalSeconds;
            foreach (var sensor in Discover().Sensors)
            {
                values[sensor.Key] = 50 + 20 * Math.Sin(seconds / 3 + sensor.Order);
            }

            return true;
        }

        public void Dispose()
        {
        }
    }
}
