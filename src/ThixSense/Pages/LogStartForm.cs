using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// "Protokoll starten …": a name and a note, which sensors (all that are not hidden, the favourites, or the sensors of chosen hardware) and the
/// interval; Starten, Zurück. LogService checks and starts it; an error shows at its field.
/// </summary>
public sealed class LogStartForm : UserControl
{
    /// <summary>The intervals offered (ms).</summary>
    public static readonly int[] Intervals = [250, 500, 1000, 2000, 5000, 10_000, 30_000, 60_000];

    private readonly TextBlock _title = new() { Text = T("Protokoll starten", "Start log") };
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TextBox _name = FormFields.TextBox();
    private readonly TextBox _note = FormFields.TextBox(T("Wofür das Protokoll ist (optional)", "What the log is for (optional)"));
    private readonly RadioButton _all = new() { GroupName = "LogSensors" };
    private readonly RadioButton _favorites = new() { GroupName = "LogSensors" };
    private readonly RadioButton _hardware = new() { Content = T("Sensoren bestimmter Hardware", "Sensors of certain hardware"), GroupName = "LogSensors" };
    private readonly StackPanel _hardwareList = new() { Spacing = 2, Margin = new Thickness(28, 2, 0, 0) };
    private readonly ComboBox _interval = new() { MinWidth = 200, ItemsSource = Intervals.Select(Texts.Interval).Select(text => F("alle {0}", "every {0}", text)).ToList() };
    private readonly Button _startButton = PageLayout.Primary("play", T("Starten", "Start"));
    private readonly List<(HardwareInfo Hardware, CheckBox Box)> _hardwareBoxes = [];

    public LogStartForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_name, T("Name des Protokolls", "Log name"));
        AutomationProperties.SetName(_interval, T("Intervall", "Interval"));
        _hardware.IsCheckedChanged += (_, _) => _hardwareList.IsVisible = _hardware.IsChecked == true;
        var sensors = new StackPanel { Spacing = 8, Children = { _all, _favorites, _hardware, _hardwareList } };
        var column = FormFields.Column(
            FormFields.Field("Name", _name, nameof(LogSession.Name)),
            FormFields.Field(T("Notiz", "Note"), _note, nameof(LogSession.Note)),
            FormFields.Field(T("Sensoren", "Sensors"), sensors, nameof(LogOptions.SensorKeys)),
            FormFields.Field(T("Intervall", "Interval"), _interval, nameof(LogOptions.IntervalMs), T("Kürzer zeigt mehr, die Datei wächst schneller.", "Shorter shows more; the file grows faster.")));
        column.Margin = new Thickness(0, 4, 0, 0);
        _startButton.IsDefault = true;
        _startButton.Click += async (_, _) =>
        {
            if (await StartAsync() is { } log)
            {
                Closed?.Invoke(this, new FormResult(F("Das Protokoll „{0}“ läuft.", "The log “{0}” is running.", log.Name), log.Id));
            }
        };
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        var body = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, body, new ActionBar { Children = { _startButton, back } });
    }

    /// <summary>The form was left: the started log, or null ("Zurück").</summary>
    public event EventHandler<FormResult?>? Closed;

    public TextBox NameBox => _name;

    public RadioButton AllSensors => _all;

    public RadioButton Favorites => _favorites;

    public RadioButton ByHardware => _hardware;

    public IReadOnlyList<CheckBox> HardwareBoxes => _hardwareBoxes.Select(item => item.Box).ToList();

    public ComboBox IntervalBox => _interval;

    public Button StartButton => _startButton;

    public InfoBar Message => _message;

    /// <summary>Fills the form from the catalog and the settings.</summary>
    public void Load()
    {
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var catalog = SensorHub.Current.Catalog;
        var settings = SettingsService.Get().Logging;
        var visible = catalog.Sensors.Where(sensor => !SensorPreferenceService.Of(sensor.Key).IsHidden).ToList();
        var favorites = SensorPreferenceService.Favorites(catalog);
        var folder = SettingsService.SensorLogFolder();
        _subtitle.Text = F("Die Werte gehen als CSV-Datei in den Ordner „{0}“ (Einstellungen › Protokolle).", "The values go as a CSV file into the folder “{0}” (Settings › Logs).",
            Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        ToolTip.SetTip(_subtitle, folder);
        _name.Text = "";
        _name.Watermark = IsGerman
            ? $"Protokoll {Core.Infrastructure.AppClock.Now:dd.MM.yyyy HH:mm}"
            : $"Log {Core.Infrastructure.AppClock.Now.ToString("g", Culture)}";
        _note.Text = "";
        _all.Content = F("Alle Sensoren ({0})", "All sensors ({0})", Ui.FormatCount(visible.Count));
        _favorites.Content = F("Nur die Favoriten ({0})", "Only the favorites ({0})", Ui.FormatCount(favorites.Count));
        _favorites.IsEnabled = favorites.Count > 0;
        _all.IsChecked = true;
        _hardwareList.Children.Clear();
        _hardwareBoxes.Clear();
        foreach (var hardware in catalog.Hardware)
        {
            var count = visible.Count(sensor => sensor.HardwareKey == hardware.Key);
            if (count == 0)
            {
                continue;
            }

            var box = new CheckBox { Content = Texts.Literal($"{hardware.Name} ({Ui.FormatCount(count)})") };
            _hardwareBoxes.Add((hardware, box));
            _hardwareList.Children.Add(box);
        }

        _hardwareList.IsVisible = false;
        var index = Array.IndexOf(Intervals, settings.IntervalMs);
        _interval.SelectedIndex = index >= 0 ? index : Array.IndexOf(Intervals, 2000);
    }

    /// <summary>
    /// Starts the log (the folder and the file are made off the UI thread; "Starten" waits); null when something is wrong (shown at its field or
    /// above – a log folder that is not there with the way to the settings).
    /// </summary>
    public async Task<LogSession?> StartAsync()
    {
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var catalog = SensorHub.Current.Catalog;
        IReadOnlyList<string> keys = [];
        if (_favorites.IsChecked == true)
        {
            keys = SensorPreferenceService.Favorites(catalog).Select(sensor => sensor.Key).ToList();
        }
        else if (_hardware.IsChecked == true)
        {
            var chosen = _hardwareBoxes.Where(item => item.Box.IsChecked == true).Select(item => item.Hardware.Key).ToHashSet();
            if (chosen.Count == 0)
            {
                FormErrors.ShowError(this, nameof(LogOptions.SensorKeys), T("Bitte mindestens eine Hardware wählen.", "Please choose at least one piece of hardware."));
                return null;
            }

            keys = catalog.Sensors.Where(sensor => chosen.Contains(sensor.HardwareKey) && !SensorPreferenceService.Of(sensor.Key).IsHidden)
                .Select(sensor => sensor.Key).ToList();
        }

        _startButton.IsEnabled = false;
        try
        {
            return await LogActions.StartAsync(new LogOptions
            {
                Name = _name.Text ?? "",
                Note = _note.Text ?? "",
                SensorKeys = keys,
                IntervalMs = Intervals[Math.Max(0, _interval.SelectedIndex)],
            });
        }
        catch (BusinessException exception) when (exception.Field == "LogFolder")
        {
            _message.Show(exception.Message, InfoSeverity.Error, T("Einstellungen › Protokolle", "Settings › Logs"),
                () => (Ui.WindowOf(this) as MainWindow)?.ShowSettings(SettingsPage.LogsTab), "settings");
            return null;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, null, _message, exception);
            return null;
        }
        finally
        {
            _startButton.IsEnabled = true;
        }
    }
}
