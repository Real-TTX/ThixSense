using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Dialogs;
using ThixSense.Pages;
using static ThixSense.Tests.UiHarness;

namespace ThixSense.Tests;

/// <summary>
/// Warnungen and Protokolle driven like a person on the demo desktop: an alert created, changed (also in °F) and deleted through its form with
/// the errors at their fields; a log started with the small form, running on its card and in the title bar, stopped, opened with its charts,
/// zoom and statistics, renamed, exported and deleted (the question answered by the test).
/// </summary>
public sealed class LogAlertUiTests : IDisposable
{
    public LogAlertUiTests()
    {
        ConfirmDialog.AnswerForTests = _ => true;
        ConfirmDialog.AskedForTests.Clear();
    }

    public void Dispose() => ConfirmDialog.AnswerForTests = null;

    [AvaloniaFact]
    public void An_alert_is_created_changed_and_deleted_through_its_form_with_the_errors_at_their_field()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        var window = Open();
        window.KeyPressQwerty(PhysicalKey.Digit5, CommandModifier);
        Settle(window);
        var page = Assert.IsType<AlertsPage>(window.CurrentPage);
        Assert.Empty(page.Rules);
        Click(page.NewButton);
        Settle(window);
        var form = page.Form;
        Assert.Equal(form, page.Content);
        Assert.False(form.DeleteButton.IsVisible);

        // without a name: the error stands at the name
        Type(window, form.NameBox, "");
        Click(form.SaveButton);
        Settle(window);
        Assert.Equal("Bitte einen Namen angeben.", ErrorAt(form, nameof(AlertInput.Name)));

        // a sensor of this computer, a threshold that is no number, then a good one
        Type(window, form.NameBox, "GPU zu heiß");
        form.BySensor.IsChecked = true;
        form.SensorBox.SelectedItem = "NVIDIA GeForce RTX 4080 › GPU-Hotspot";
        Settle(window);
        Assert.Equal("°C", form.UnitText);
        Assert.False(form.RoleBox.IsVisible);
        Type(window, form.ThresholdBox, "heiß");
        Click(form.SaveButton);
        Settle(window);
        Assert.StartsWith("Bitte eine Zahl", ErrorAt(form, nameof(AlertInput.Threshold)));
        Assert.Null(ErrorAt(form, nameof(AlertInput.Name)));
        Type(window, form.ThresholdBox, "85,5");
        Type(window, form.DurationBox, "5000");
        Click(form.SaveButton);
        Settle(window);
        Assert.StartsWith("Die Dauer muss", ErrorAt(form, nameof(AlertInput.DurationSeconds)));
        Type(window, form.DurationBox, "20");
        Click(form.SaveButton);
        Settle(window);
        var rule = Assert.Single(AlertService.List());
        Assert.Equal(("GPU zu heiß", "demo/gpu/temperature/hotspot", 85.5, 20, ComputerService.ThisComputerId),
            (rule.Name, rule.SensorKey, rule.Threshold, rule.DurationSeconds, rule.ComputerId!.Value));
        Assert.NotEqual(form, page.Content);
        Assert.Contains("ist gespeichert", page.Message.Text);
        Assert.Equal(rule.Id, (page.Table.SelectedItem as AlertRule)?.Id);
        Save(window, "alerts-list");

        // in °F the form shows and takes °F; the rule keeps °C
        SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Fahrenheit });
        page.Table.List.ContainerFromIndex(0)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        Assert.Equal(form, page.Content);
        Assert.Equal("°F", form.UnitText);
        Assert.Equal("185,9", form.ThresholdBox.Text);
        Type(window, form.ThresholdBox, "194");
        Click(form.SaveButton);
        Settle(window);
        Assert.Equal(90, AlertService.Get(rule.Id)!.Threshold, 3);
        SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Celsius });

        // switched off from the list, then deleted in the form (the question answered yes)
        page.Table.SelectedItem = page.Rules.Single();
        Click(page.ToggleButton);
        Settle(window);
        Assert.False(AlertService.Get(rule.Id)!.IsEnabled);
        Click(page.EditButton);
        Settle(window);
        Assert.True(form.DeleteButton.IsVisible);
        Click(form.DeleteButton);
        Settle(window);
        Assert.Contains("Warnung löschen?", ConfirmDialog.AskedForTests);
        Assert.Empty(AlertService.List());
        Assert.Contains("ist gelöscht", page.Message.Text);

        // by role: the threshold's unit follows the role
        page.ShowNew(null);
        Settle(window);
        Assert.True(form.ByRole.IsChecked);
        form.RoleBox.SelectedItem = SensorFormat.RoleName(SensorRole.NetworkDownload);
        Settle(window);
        Assert.Equal("MB/s", form.UnitText);
        Type(window, form.NameBox, "Download");
        Type(window, form.ThresholdBox, "100");
        Click(form.SaveButton);
        Settle(window);
        var byRole = Assert.Single(AlertService.List());
        Assert.Equal((SensorRole.NetworkDownload, "", 100d * 1024 * 1024, (Guid?)null), (byRole.Role, byRole.SensorKey, byRole.Threshold, byRole.ComputerId));
        window.Close();
    }

    [AvaloniaFact]
    public void A_log_is_started_stopped_opened_exported_and_deleted()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        var window = Open();
        window.KeyPressQwerty(PhysicalKey.Digit4, CommandModifier);
        Settle(window);
        var page = Assert.IsType<LogsPage>(window.CurrentPage);
        Assert.False(page.RunningCard.IsVisible);

        // the small form: hardware without a choice is refused at its field, then the graphics card every second
        Click(page.StartButton);
        Settle(window);
        var start = page.StartForm;
        Assert.False(start.Favorites.IsEnabled);
        Type(window, start.NameBox, "Benchmark");
        start.ByHardware.IsChecked = true;
        Click(start.StartButton);
        Settle(window);
        Assert.Equal("Bitte mindestens eine Hardware wählen.", ErrorAt(start, nameof(LogOptions.SensorKeys)));
        start.HardwareBoxes.First(box => (box.Content as string ?? "").StartsWith("NVIDIA", StringComparison.Ordinal)).IsChecked = true;
        start.IntervalBox.SelectedIndex = Array.IndexOf(LogStartForm.Intervals, 1000);
        Click(start.StartButton);
        Settle(window);
        Assert.True(LogService.IsRunning);
        Assert.Equal(12, LogService.Current!.Sensors.Count);
        Assert.True(page.RunningCard.IsVisible);
        Assert.False(page.StartButton.IsEnabled);

        // it runs: the card and the title bar tell its time and samples
        Tick(count: 6);
        Settle(window);
        Assert.Contains("Benchmark", page.RunningText);
        Assert.Contains("Messungen", page.RunningText);
        Assert.StartsWith("Protokoll läuft · 00:0", window.StatusLine);
        Save(window, "logs-running");

        // stopped on its card: the list has it, "Öffnen" in the message opens it
        Click(page.RunningStopButton);
        Settle(window);
        Assert.False(LogService.IsRunning);
        var log = Assert.Single(page.Logs);
        Assert.True(log.SampleCount >= 5);
        Assert.StartsWith("Das Protokoll „Benchmark“ ist gespeichert", page.Message.Text);
        Click(page.Message.ActionButton);
        Settle(window, waitLonger: true);
        var form = page.Form;
        Assert.Equal(form, page.Content);
        Assert.Equal(log.Id, form.Log!.Id);

        // the chart: four of twelve chosen, at most eight, one chart per unit; a zoom of one is a zoom of all
        Assert.Equal(12, form.SensorPicks.Count);
        Assert.Equal(4, form.SensorPicks.Count(box => box.IsChecked == true));
        foreach (var box in form.SensorPicks.Where(box => box.IsChecked != true).Take(5))
        {
            box.IsChecked = true;
        }

        Settle(window);
        Assert.Equal(LogForm.MaxChartSensors, form.SensorPicks.Count(box => box.IsChecked == true));
        Assert.All(form.SensorPicks.Where(box => box.IsChecked != true), box => Assert.False(box.IsEnabled));
        Assert.True(form.Charts.Count >= 2);
        Assert.Equal(form.Charts.Select(chart => chart.Unit).Distinct().Count(), form.Charts.Count);
        var (from, to) = form.Charts[0].ShownRange;
        form.Charts[0].ZoomTo(from.AddSeconds(1), to.AddSeconds(-1));
        Settle(window);
        Assert.All(form.Charts, chart => Assert.True(chart.IsZoomed));
        Assert.True(form.ResetZoomButton.IsVisible);
        Click(form.ResetZoomButton);
        Settle(window);
        Assert.All(form.Charts, chart => Assert.False(chart.IsZoomed));
        Save(window, "log-chart");

        // the statistics with their search
        form.SelectTab(LogForm.StatisticsTab);
        Settle(window);
        Assert.Equal(12, form.Statistics.Items.Count);
        Type(window, form.StatisticsToolbar.Search, "Hotspot");
        Settle(window);
        Assert.Single(form.Statistics.Items);

        // Allgemein: renamed and a note
        form.SelectTab(LogForm.GeneralTab);
        Settle(window);
        Assert.True(form.SaveButton.IsVisible);
        Type(window, form.NameBox, "");
        Click(form.SaveButton);
        Settle(window);
        Assert.Equal("Bitte einen Namen angeben.", ErrorAt(form, nameof(LogSession.Name)));
        Type(window, form.NameBox, "Benchmark 3DMark");
        Type(window, form.NoteBox, "Time Spy");
        Click(form.SaveButton);
        Settle(window);
        Assert.Equal(("Benchmark 3DMark", "Time Spy"), (LogService.Get(log.Id)!.Name, LogService.Get(log.Id)!.Note));

        // exported (the save dialog's answer), then deleted with its file
        page.ShowLog(log.Id);
        Settle(window);
        var target = Path.Combine(data.Folder, "export.csv");
        Assert.True(form.ExportTo(target));
        var bytes = File.ReadAllBytes(target);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.StartsWith("Zeit;NVIDIA GeForce RTX 4080 – GPU-Kern [°C]", Encoding.UTF8.GetString(bytes[3..]));
        Assert.False(form.ExportTo("export.csv"));
        Assert.Equal("Bitte einen vollständigen Dateipfad angeben.", form.Message.Text);
        var file = LogService.Get(log.Id)!.FileName;
        Assert.True(File.Exists(file));
        Click(form.DeleteButton);
        Settle(window);
        Assert.Contains("Protokoll löschen?", ConfirmDialog.AskedForTests);
        Assert.Empty(LogService.List());
        Assert.False(File.Exists(file));
        Assert.Contains("ist gelöscht", page.Message.Text);

        // "Ordner öffnen" opens the folder of the logs (made when missing)
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        Click(page.FolderButton);
        Assert.Equal([SettingsService.SensorLogFolder()], opened);
        Assert.True(Directory.Exists(SettingsService.SensorLogFolder()));
        window.Close();
    }

    [AvaloniaFact]
    public void A_log_of_another_computer_without_its_values_says_where_they_are()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 1, start: Start);
        SampleData.Create();
        var session = LogService.List().First(log => log.ComputerId == SampleData.MacBookId);
        SenseStore.Save(session with { Samples = null }, SyncState.Synced);
        var window = Open();
        window.ShowLog(session.Id);
        Settle(window, waitLonger: true);
        var form = window.LogsPage.Form;
        Assert.Empty(form.Charts);
        Assert.False(form.ExportButton.IsEnabled);
        Assert.Equal(4, LogService.Get(session.Id)!.Sensors.Count);
        form.SelectTab(LogForm.StatisticsTab);
        Settle(window);
        Assert.Equal(4, form.Statistics.Items.Count);
        window.ShowLogs();
        Settle(window);
        Save(window, "logs-other-computer");
        window.Close();
    }
}
