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

    private readonly TextBlock _title = new() { Text = "Protokoll starten" };
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TextBox _name = FormFields.TextBox();
    private readonly TextBox _note = FormFields.TextBox("Wofür das Protokoll ist (optional)");
    private readonly RadioButton _all = new() { GroupName = "LogSensors" };
    private readonly RadioButton _favorites = new() { GroupName = "LogSensors" };
    private readonly RadioButton _hardware = new() { Content = "Sensoren bestimmter Hardware", GroupName = "LogSensors" };
    private readonly StackPanel _hardwareList = new() { Spacing = 2, Margin = new Thickness(28, 2, 0, 0) };
    private readonly ComboBox _interval = new() { MinWidth = 200, ItemsSource = Intervals.Select(Texts.Interval).Select(text => $"alle {text}").ToList() };
    private readonly Button _startButton = PageLayout.Primary("play", "Starten");
    private readonly List<(HardwareInfo Hardware, CheckBox Box)> _hardwareBoxes = [];

    public LogStartForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_name, "Name des Protokolls");
        AutomationProperties.SetName(_interval, "Intervall");
        _hardware.IsCheckedChanged += (_, _) => _hardwareList.IsVisible = _hardware.IsChecked == true;
        var sensors = new StackPanel { Spacing = 8, Children = { _all, _favorites, _hardware, _hardwareList } };
        var column = FormFields.Column(
            FormFields.Field("Name", _name, nameof(LogSession.Name)),
            FormFields.Field("Notiz", _note, nameof(LogSession.Note)),
            FormFields.Field("Sensoren", sensors, nameof(LogOptions.SensorKeys)),
            FormFields.Field("Intervall", _interval, nameof(LogOptions.IntervalMs), "Kürzer zeigt mehr, die Datei wächst schneller."));
        column.Margin = new Thickness(0, 4, 0, 0);
        _startButton.IsDefault = true;
        _startButton.Click += async (_, _) =>
        {
            if (await StartAsync() is { } log)
            {
                Closed?.Invoke(this, new FormResult($"Das Protokoll „{log.Name}“ läuft.", log.Id));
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
        _subtitle.Text = $"Die Werte gehen als CSV-Datei in den Ordner „{Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}“ (Einstellungen › Protokolle).";
        ToolTip.SetTip(_subtitle, folder);
        _name.Text = "";
        _name.Watermark = $"Protokoll {Core.Infrastructure.AppClock.Now:dd.MM.yyyy HH:mm}";
        _note.Text = "";
        _all.Content = $"Alle Sensoren ({Ui.FormatCount(visible.Count)})";
        _favorites.Content = $"Nur die Favoriten ({Ui.FormatCount(favorites.Count)})";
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
                FormErrors.ShowError(this, nameof(LogOptions.SensorKeys), "Bitte mindestens eine Hardware wählen.");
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
            _message.Show(exception.Message, InfoSeverity.Error, "Einstellungen › Protokolle",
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
