using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatCloud.Contract;
using MatDesktop;
using ThixSense.Compact;
using ThixSense.Core.Business;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows.Native;
using ThixSense.Pages;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

namespace ThixSense.Tests;

/// <summary>
/// ThixSense in English (MatDesign docs/LANGUAGES.md, section 6): every page, tab and form of the main window, the compact view, its menu, the tray menu and the setup,
/// opened with the sample data and the demo desktop, show no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are
/// what a person reads or hears: the text of a text block, the content and header of a control, a watermark, a tooltip, the name for a screen reader, the title,
/// description, label and hint of MatDesktop's rows and fields. What the user or the hardware named (the computers, the hardware models of the demo summary, the folder
/// of the logs on Anna's disk, the folder of the sensor service) is data and stays as it is: <see cref="IsData"/>.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes (the sample alerts and logs, the demo's sensors) is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        CompactWindow.CloseCurrent();
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Sensor(?:en|dienst)|Protokoll|Protokolle|Warnung|Warnungen|Geräte?|Einstellungen|Übersicht|Kompaktansicht|Aktuell|Durchschnitt|Temperatur|Takt|Leistung|Spannung|Strom|Lüfter|Laufwerk|Laufwerke|Netzwerk|Akku|Kern|Paket|Speichern|Zurück|Abbrechen|Ordner|Datei|Dateien|Suchen|Neu|Strg|Uhr|Anmelden|Trennen|Verbindungen?|Std|Gestern|Heute|Bericht|Verlauf|Diagramm|Statistik|Allgemein|Erweitert|Infobereich|Beenden|gesamt|Auslastung|Grafikkarte|Arbeitsspeicher|Prozessor)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_page_tab_and_form_speaks_english()
    {
        Assert.False(MatLanguage.IsGerman);
        SampleData.Create();
        _data.UseDemo(ticks: 5, start: Start);
        var data = DataTexts();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = Open();

        void Look(Window shown, string where)
        {
            Settle(shown, waitLonger: true);
            foreach (var text in TextsOf(shown))
            {
                if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        // every tab of every tab control on screen, one after the other (nested ones too: they are on screen once their tab is chosen)
        void LookWithTabs(string where)
        {
            Look(window, where);
            foreach (var tabs in window.GetVisualDescendants().OfType<TabControl>().Where(tabs => tabs.IsEffectivelyVisible).ToList())
            {
                var chosen = tabs.SelectedIndex;
                for (var index = 0; index < tabs.ItemCount; index++)
                {
                    tabs.SelectedIndex = index;
                    Look(window, $"{where}, tab {(tabs.Items[index] as TabItem)?.Header ?? index}");
                }

                tabs.SelectedIndex = chosen;
            }
        }

        window.ShowOverview();
        LookWithTabs("Overview");
        window.ShowSensors();
        LookWithTabs("Sensors");
        window.SensorsPage.CompactDensity.IsChecked = true;
        LookWithTabs("Sensors, tight rows");
        window.SensorsPage.CompactDensity.IsChecked = false;
        window.ShowSensors(onlyFavorites: true);
        LookWithTabs("Sensors, favorites");
        window.ShowSensor("demo/cpu/temperature/package");
        LookWithTabs("Sensor");
        window.SensorsPage.ShowList();

        window.ShowSystem();
        WaitFor(window, () => !window.SystemPage.IsLoading);
        LookWithTabs("System");

        window.ShowLogs();
        WaitFor(window, () => !window.LogsPage.IsLoading && window.LogsPage.Logs.Count > 0);
        LookWithTabs("Logs");
        foreach (var log in LogService.List())
        {
            window.ShowLog(log.Id);
            WaitFor(window, () => !window.LogsPage.Form.IsReadingSamples);
            LookWithTabs($"Log {log.Name}");
        }

        window.LogsPage.ShowStart();
        LookWithTabs("Start a log");
        window.LogsPage.ShowList();

        window.ShowAlerts();
        LookWithTabs("Alerts");
        foreach (var rule in AlertService.List())
        {
            window.ShowAlert(rule.Id);
            LookWithTabs($"Alert {rule.Name}");
        }

        window.ShowNewAlert();
        LookWithTabs("New alert");
        window.ShowNewAlert("demo/cpu/temperature/package");
        LookWithTabs("New alert for a sensor");
        window.AlertsPage.ShowList();

        window.ShowDevices();
        LookWithTabs("Devices, not connected");
        SettingsService.UpdateCloud(_ => new CloudSettings
        {
            ServerUrl = "https://cloud.example.org", UserName = "anna", DisplayName = "Anna Berger", DeviceName = "ANNA-PC", DeviceId = 7,
        });
        window.DevicesPage.ShowList();
        LookWithTabs("Devices");
        foreach (var computer in ComputerService.List())
        {
            window.DevicesPage.ShowDetail(computer);
            LookWithTabs($"Device {computer.Name}");
        }

        window.DevicesPage.ShowList();
        window.ShowSettings(SettingsPage.CloudTab);
        LookWithTabs("Settings, signed in");
        SettingsService.UpdateCloud(_ => new CloudSettings());

        foreach (var tab in new[]
                 {
                     SettingsPage.GeneralTab, SettingsPage.CompactTab, SettingsPage.TrayTab, SettingsPage.LogsTab, SettingsPage.SensorsTab, SettingsPage.CloudTab,
                     SettingsPage.UpdatesTab, SettingsPage.AdvancedTab,
                 })
        {
            window.ShowSettings(tab);
            if (tab != SettingsPage.SensorsTab)
            {
                Look(window, $"Settings, {tab}");
                continue;
            }

            // the sensor service in its states (asked off the UI thread: the look waits for the pinned answer)
            foreach (var state in new[] { ServiceRunState.NotInstalled, ServiceRunState.Stopped, ServiceRunState.Running })
            {
                SensorServiceManager.FactsForTests = () => new SensorServiceFacts(state, null, null, state == ServiceRunState.NotInstalled ? null : "0.9.0", null, PawnIoOurs: false);
                Await(window, window.SettingsPage.LoadServiceAsync().ContinueWith(_ => true));
                Look(window, $"Settings, {tab}, service {state}");
            }

            SensorServiceManager.FactsForTests = null;
        }

        window.ShowSettings(SettingsPage.CloudTab);
        window.SettingsPage.ShowBrowserCode(new DeviceLinkStart("KXQ4-7MPA", "https://cloud.example.org/Connect?code=KXQ4-7MPA", "", 600, 2));
        Look(window, "Settings, the code of the sign-in in the browser");
        window.SettingsPage.ShowSignInWay(password: true);
        Look(window, "Settings, the sign-in with a password");
        window.SettingsPage.ShowSignInWay(password: false);

        window.ShowAbout();
        Look(window, "About");

        // the compact view and its menu
        Click(window.CompactViewButton);
        var compact = Assert.IsType<CompactWindow>(CompactWindow.Current);
        Look(compact, "Compact view");
        var menu = new ContextMenu();
        compact.FillMenu(menu);
        foreach (var text in MenuTexts(menu.Items))
        {
            if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
            {
                found.Add($"Compact view, menu: {text}");
            }
        }

        CompactWindow.CloseCurrent();

        // the tray menu (MatDesktop's own entries and ThixSense's), with a running log too
        using (var tray = new Tray.TrayIcon(App.Instance))
        {
            void LookAtTray(string where)
            {
                foreach (var text in tray.Menu.Build().Select(entry => entry.Text).Where(text => !string.IsNullOrWhiteSpace(text)))
                {
                    if (!Allowed.Contains(text!) && !IsData(text!, data) && GermanWord().IsMatch(text!))
                    {
                        found.Add($"{where}: {text}");
                    }
                }
            }

            LookAtTray("Tray menu");
            tray.Menu.Build().First(entry => entry.Text == "Start log").Run?.Invoke();
            WaitFor(null, () => LogService.IsRunning);
            tray.Refresh();
            LookAtTray("Tray menu, a log running");
            tray.Menu.Build().First(entry => entry.Text == "Stop log").Run?.Invoke();
            WaitFor(null, () => !LogService.IsRunning);
        }

        // the setup (Windows only)
        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.ThixSenseSetup.Create(uninstall, update, "1.0.0", @"C:\Users\Anna\AppData\Local\Programs\ThixSense", _ => Task.CompletedTask);
                setup.Show();
                Look(setup, $"Setup (uninstall {uninstall}, update {update})");
                if (!uninstall && !update)
                {
                    setup.GoTo(MatSetupStepKind.Options);
                    Look(setup, "Setup, options");
                }

                setup.Close();
            }
        }

        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Values_follow_the_language()
    {
        Assert.Equal("RPM", SensorFormat.Unit(SensorKind.Fan));
        Assert.Equal("Temperature", SensorFormat.KindName(SensorKind.Temperature));
        Assert.Equal("Fan", SensorFormat.KindName(SensorKind.Fan));
    }

    /// <summary>The names of the user's and the hardware's things: the computers, the hardware and the models of the demo, the summary's values, the logs' folder.</summary>
    private static HashSet<string> DataTexts()
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            words.Add(part);
            foreach (var piece in part.Split('/', '\\', ' ', '.', '-', '_', '(', ')', ','))
            {
                if (piece.Length > 2)
                {
                    words.Add(piece);
                }
            }
        }

        foreach (var computer in ComputerService.List())
        {
            Add(computer.Name);
        }

        // folders on the disk: the logs in Anna's documents, the folder of the sensor service (Sensordienst, named in German on every system)
        Add(SettingsService.Get().Logging.Folder);
        Add(SensorServiceManager.ServiceFolder);
        Add(Core.Infrastructure.AppPaths.DataDirectory);
        return words;
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    private static IEnumerable<string> MenuTexts(IEnumerable<object?> items)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (item.Header is string header && !string.IsNullOrWhiteSpace(header))
            {
                yield return header.Trim();
            }

            foreach (var text in MenuTexts(item.Items))
            {
                yield return text;
            }
        }
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
