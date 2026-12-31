using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ThixSense.Compact;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

namespace ThixSense.Tests;

/// <summary>
/// The narrowest window ThixSense allows (860 px, half a laptop screen): the sensor names stay readable – the value columns make room, Verlauf
/// first –, the log list leaves out its counts before its names shrink, and the title bar keeps its button of the compact view whole.
/// </summary>
public sealed class NarrowWindowUiTests
{
    [AvaloniaFact]
    public void In_the_narrowest_window_the_sensor_names_stay_readable_and_value_columns_make_room()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        var window = Open(860, 720);
        window.ShowSensors();
        Settle(window, waitLonger: true);
        var tree = window.SensorsPage.Tree;
        Assert.True(tree.HiddenColumns >= 1);
        Assert.DoesNotContain("Verlauf", tree.ShownColumns);
        Assert.Contains("Aktuell", tree.ShownColumns);
        Assert.Contains("Maximum", tree.ShownColumns);
        Assert.All(tree.Rows.Take(30), row => Assert.True(row.NameColumnWidth >= SensorTree.MinNameWidth - 1, $"{row.NameText}: {row.NameColumnWidth} px"));
        Save(window, "sensors-860");

        // the tight rows need less room
        window.SensorsPage.CompactDensity.IsChecked = true;
        Settle(window, waitLonger: true);
        Assert.True(tree.HiddenColumns <= 1);
        Assert.All(tree.Rows.Take(30), row => Assert.True(row.NameColumnWidth >= SensorTree.MinNameWidth - 1, $"{row.NameText}: {row.NameColumnWidth} px"));
        Save(window, "sensors-compact-860");
        window.SensorsPage.CompactDensity.IsChecked = false;

        // wide again: every column
        window.Width = 1400;
        Settle(window, waitLonger: true);
        Assert.Equal(0, tree.HiddenColumns);
        Assert.Equal(["Sensor", "Aktuell", "Minimum", "Maximum", "Durchschnitt", "Verlauf"], tree.ShownColumns);
        window.Close();
    }

    [AvaloniaFact]
    public void In_the_narrowest_window_the_log_list_leaves_out_its_counts_before_the_names_shrink()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 1, start: Start);
        SampleData.Create();
        var window = Open(860, 720);
        window.ShowLogs();
        var page = window.LogsPage;
        WaitFor(window, () => !page.IsLoading && page.Logs.Count == 2);
        Assert.True(page.Table.IsColumnVisible(0));
        Assert.True(page.Table.IsColumnVisible(1));
        Assert.False(page.Table.IsColumnVisible(5)); // Sensoren
        Assert.False(page.Table.IsColumnVisible(4)); // Messungen
        Assert.True(page.Table.IsColumnVisible(3)); // Dauer
        Save(window, "logs-860");

        window.Width = 1400;
        Settle(window, waitLonger: true);
        Assert.All(Enumerable.Range(0, 6), column => Assert.True(page.Table.IsColumnVisible(column)));
        window.Close();
    }

    [AvaloniaFact]
    public void In_the_narrowest_window_the_title_bar_keeps_the_button_of_the_compact_view_whole()
    {
        using var data = new TestData();
        SensorHub.UseSourceForTests(new LongNamedSource());
        UiHarness.Tick();
        var window = Open(860, 720);
        CompactWindow.Open();
        Settle(window);
        Assert.EndsWith("Sensoren · LibreHardwareMonitor", window.StatusLine);
        Assert.Equal("Kompaktansicht schließen", Avalonia.Automation.AutomationProperties.GetName(window.CompactViewButton));

        var button = window.CompactViewButton;
        var status = window.GetVisualDescendantsNamed<Button>("StatusButton");
        var whole = button.DesiredSize.Width - button.Margin.Left - button.Margin.Right;
        Assert.True(button.Bounds.Width >= whole - 1, $"the button is squeezed to {button.Bounds.Width} of {whole} px");
        Assert.True(button.Bounds.Right <= ((Control)button.Parent!).Bounds.Width + 0.5);
        Assert.True(status.Bounds.Right <= button.Bounds.Left + 0.5, "the state runs into the button");
        Save(window, "title-bar-860");
        CompactWindow.CloseCurrent();
        window.Close();
    }

    /// <summary>The demo desktop under the long name of the Windows source.</summary>
    private sealed class LongNamedSource : ISensorSource
    {
        private readonly DemoSensorSource _demo = new();

        public SourceStatus Status => _demo.Status with { SourceName = "LibreHardwareMonitor" };

        public SensorCatalog Discover() => _demo.Discover();

        public bool Poll(IDictionary<string, double> values) => _demo.Poll(values);

        public void Dispose() => _demo.Dispose();
    }
}

/// <summary>Finds a named control of the window.</summary>
internal static class VisualNames
{
    public static T GetVisualDescendantsNamed<T>(this Window window, string name)
        where T : Control =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<T>().First(control => control.Name == name);
}
