using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Dialogs;
using ThixSense.Pages;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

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

        // a sensor of this computer – the choice never lists two alike: sensors of one name on one card say their kind
        var choices = form.SensorBox.Items.Cast<string>().ToList();
        Assert.Equal(choices.Count, choices.Distinct().Count());
        Assert.Contains("NVIDIA GeForce RTX 4080 › GPU-Kern (Temperatur)", choices);
        Assert.Contains("NVIDIA GeForce RTX 4080 › GPU-Kern (Auslastung)", choices);

        // a threshold that is no number, then a good one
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
    public void A_threshold_typed_with_the_German_thousands_dot_is_the_number_the_page_shows()
    {
        // the way ThixSense writes numbers ("4.812 MHz", "1.250 U/min") is the way they are read back; a decimal point still works
        foreach (var (text, number) in new[] { ("4.500", 4500d), ("4.500,5", 4500.5), ("1,25", 1.25), ("1.25", 1.25), ("0.500", 0.5), ("−12,5", -12.5), ("1 250", 1250), ("85", 85) })
        {
            Assert.True(Ui.TryParseNumber(text, out var value), text);
            Assert.Equal(number, value, 6);
        }

        Assert.False(Ui.TryParseNumber("heiß", out _));
        Assert.False(Ui.TryParseNumber("1,250.5", out _));
        Assert.True(Ui.TryParseWholeNumber("3.600", out var seconds));
        Assert.Equal(3600, seconds);
        Assert.False(Ui.TryParseWholeNumber("1.5", out _));

        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        var window = Open();
        window.ShowNewAlert();
        Settle(window);
        var form = window.AlertsPage.Form;
        form.RoleBox.SelectedItem = SensorFormat.RoleName(SensorRole.CpuClock);
        Settle(window);
        Assert.Equal("MHz", form.UnitText);
        Type(window, form.NameBox, "Takt zu niedrig");
        form.ComparisonBox.SelectedIndex = 1;
        Type(window, form.ThresholdBox, "3.000");
        Type(window, form.DurationBox, "1.200");
        Click(form.SaveButton);
        Settle(window);
        var rule = Assert.Single(AlertService.List());
        Assert.Equal((3000d, 1200), (rule.Threshold, rule.DurationSeconds));
        window.Close();
    }

    [AvaloniaFact]
    public void Protokoll_starten_is_left_out_of_a_rule_of_this_computer_when_a_policy_forbids_logs()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 3, start: Start);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableLogging");
        var window = Open();
        window.ShowNewAlert("demo/gpu/temperature/hotspot");
        Settle(window);
        var form = window.AlertsPage.Form;
        Assert.True(form.BySensor.IsChecked);
        Assert.False(form.StartLogBox.IsVisible);

        // a rule for every computer may still start a log on the others
        form.ByRole.IsChecked = true;
        Settle(window);
        Assert.True(form.StartLogBox.IsVisible);
        Assert.Contains("Richtlinie", ToolTip.GetTip(form.StartLogBox) as string);

        // a rule of this computer saves without a log it could never start
        form.BySensor.IsChecked = true;
        form.StartLogBox.IsChecked = true;
        Click(form.SaveButton);
        Settle(window);
        Assert.False(Assert.Single(AlertService.List()).StartLog);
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
        WaitFor(window, () => page.Content != start);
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

        // stopped on its card (off the UI thread): the list has it, "Öffnen" in the message opens it
        Click(page.RunningStopButton);
        WaitFor(window, () => !LogService.IsRunning && page.Logs.Count == 1 && page.Logs[0].End is not null && !page.IsLoading);
        var log = Assert.Single(page.Logs);
        Assert.True(log.SampleCount >= 5);
        Assert.StartsWith("Das Protokoll „Benchmark“ ist gespeichert", page.Message.Text);
        Click(page.Message.ActionButton);
        Settle(window);
        var form = page.Form;
        Assert.Equal(form, page.Content);
        Assert.Equal(log.Id, form.Log!.Id);

        // the values come from the file off the UI thread: meanwhile the chart says so
        WaitFor(window, () => !form.IsReadingSamples);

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

        // eight picks, eight colours (by pick, not by the sensor's place in the log); a sensor taken out gives its colour to the next one chosen
        var colors = Enumerable.Range(0, form.SensorPicks.Count).Select(form.ColorOfPick).OfType<int>().ToList();
        Assert.Equal(LogForm.MaxChartSensors, colors.Distinct().Count());
        var first = form.SensorPicks[0];
        var freed = form.ColorOfPick(0);
        first.IsChecked = false;
        var next = form.SensorPicks.Last(box => box.IsChecked != true && box != first);
        next.IsChecked = true;
        Assert.Equal(freed, form.ColorOfPick(form.SensorPicks.ToList().IndexOf(next)));
        Assert.Null(form.ColorOfPick(0));
        next.IsChecked = false;
        first.IsChecked = true;
        Settle(window);

        // sensors of the same name on one card say their kind ("GPU-Kern (Temperatur)", "GPU-Kern (Auslastung)")
        var pickNames = form.SensorPicks.Select(box => Avalonia.Automation.AutomationProperties.GetName(box)).ToList();
        Assert.Equal(pickNames.Count, pickNames.Distinct().Count());
        Assert.Contains("NVIDIA GeForce RTX 4080 – GPU-Kern (Temperatur)", pickNames);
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

        // exported (the save dialog's answer, off the UI thread), then deleted with its file
        page.ShowLog(log.Id);
        WaitFor(window, () => !form.IsReadingSamples);
        var target = Path.Combine(data.Folder, "export.csv");
        Assert.True(Await(window, form.ExportToAsync(target)));
        var bytes = File.ReadAllBytes(target);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.StartsWith("Zeit;NVIDIA GeForce RTX 4080 – GPU-Kern [°C]", Encoding.UTF8.GetString(bytes[3..]));
        Assert.False(Await(window, form.ExportToAsync("export.csv")));
        Assert.Equal("Bitte einen vollständigen Dateipfad angeben.", form.Message.Text);
        var file = LogService.Get(log.Id)!.FileName;
        Assert.True(File.Exists(file));
        Click(form.DeleteButton);
        WaitFor(window, () => page.Logs.Count == 0);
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
    public void Many_changes_of_the_logs_read_the_list_off_the_UI_thread_once_for_many_and_not_while_another_page_shows()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 1, start: Start);
        SampleData.Create();
        var window = Open();
        window.ShowLogs();
        var page = window.LogsPage;
        WaitFor(window, () => !page.IsLoading && page.Logs.Count == 2);

        // a sync brings thirty logs at once: thirty changes, the list is read once or twice
        var before = page.Loads;
        for (var change = 0; change < 30; change++)
        {
            DataEvents.Raise(EntityKind.Log, Guid.NewGuid(), isRemote: true);
        }

        WaitFor(window, () => !page.IsLoading);
        Assert.InRange(page.Loads - before, 1, 2);

        // on another page the changes only mark the list; it is read when it shows again
        window.ShowOverview();
        Settle(window);
        before = page.Loads;
        for (var change = 0; change < 10; change++)
        {
            DataEvents.Raise(EntityKind.Log, Guid.NewGuid(), isRemote: true);
        }

        Settle(window);
        Assert.Equal(before, page.Loads);
        window.ShowLogs();
        WaitFor(window, () => !page.IsLoading);
        Assert.Equal(before + 1, page.Loads);
        window.Close();
    }

    [AvaloniaFact]
    public void A_log_folder_that_cannot_be_written_is_said_in_German_with_the_way_to_the_settings()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 2, start: Start);
        var blocker = Path.Combine(data.Folder, "kein-ordner.txt");
        File.WriteAllText(blocker, "a file where the folder should be (a USB drive or a NAS that is not there)");
        var folder = Path.Combine(blocker, "Protokolle");
        SettingsService.Update(settings => settings with { Logging = settings.Logging with { Folder = folder } });
        var window = Open();
        window.ShowLogs();
        Settle(window);
        var page = window.LogsPage;
        page.ShowStart();
        Settle(window);
        var start = page.StartForm;
        Click(start.StartButton);
        WaitFor(window, () => start.Message.IsVisible);
        Assert.Equal(start, page.Content);
        Assert.False(LogService.IsRunning);
        Assert.Equal(InfoSeverity.Error, start.Message.Severity);
        Assert.Contains(folder, start.Message.Text);
        Assert.DoesNotContain("Unerwarteter Fehler", start.Message.Text);
        Save(window, "log-start-folder-missing");

        // the sensors page says the same at its message
        window.ShowSensors();
        Settle(window);
        Click(window.SensorsPage.LogButton);
        WaitFor(window, () => window.SensorsPage.Message.IsVisible);
        Assert.Equal(InfoSeverity.Error, window.SensorsPage.Message.Severity);
        Assert.Contains(folder, window.SensorsPage.Message.Text);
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
