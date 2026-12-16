using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;
using ThixSense.Dialogs;

namespace ThixSense.Pages;

/// <summary>
/// One log: the tabs Diagramm (choose up to eight of its sensors; one line chart per unit over the whole log, a drag zooms into a range – every
/// chart follows), Statistik (minimum, maximum and average of every sensor, with a search) and Allgemein (name and note, the facts). Speichern,
/// Zurück, "CSV exportieren …", gap, Löschen. A log of another computer whose values stayed there shows that instead of the chart.
/// </summary>
public sealed class LogForm : UserControl
{
    public static string ChartTab => T("Diagramm", "Chart");
    public static string StatisticsTab => T("Statistik", "Statistics");
    public static string GeneralTab => T("Allgemein", "General");

    /// <summary>How many sensors a chart takes at most (eight colours of the palette).</summary>
    public const int MaxChartSensors = 8;

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly StackPanel _picks = new() { Spacing = 2 };
    private readonly Panel _charts = new();
    private readonly Button _resetZoom = PageLayout.Button("zoom-out", T("Zoom zurücksetzen", "Reset zoom"));
    private readonly TextBlock _chartHint = new() { Text = T("Ziehe über das Diagramm, um einen Bereich zu vergrößern.", "Drag across the chart to zoom into a range."), VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _chartArea = new();
    private readonly Control _chartView;
    private readonly ListToolbar _statisticsToolbar = new(T("Sensoren durchsuchen", "Search sensors"));
    private readonly DataTable _statistics;
    private readonly TextBox _name = FormFields.TextBox();
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, Watermark = T("Wofür das Protokoll war", "What the log was for") };
    private readonly MatFacts _facts = new() { LabelWidth = 150 };
    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _exportButton = PageLayout.Button("download", T("CSV exportieren …", "Export CSV …"));
    private readonly Button _deleteButton = PageLayout.Delete();
    private readonly List<CheckBox> _pickBoxes = [];
    private readonly List<Ellipse> _pickDots = [];
    private readonly Dictionary<int, int> _pickColors = [];
    private readonly List<LineChart> _chartList = [];
    private HashSet<string> _twins = [];
    private LogSession? _log;
    private LogSamples _samples = LogSamples.Empty;
    private bool _isReadingSamples;
    private string? _samplesError;
    private int _loadVersion;

    public LogForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_name, T("Name des Protokolls", "Log name"));
        AutomationProperties.SetName(_note, T("Notiz", "Note"));
        _chartHint.Themed("MatText.Faint");
        _resetZoom.IsVisible = false;
        _resetZoom.Click += (_, _) =>
        {
            foreach (var chart in _chartList)
            {
                chart.ResetZoom();
            }
        };

        var pickHeader = new TextBlock { Text = F("Sensoren (bis zu {0})", "Sensors (up to {0})", MaxChartSensors), Margin = new Thickness(0, 0, 0, 8) }.Themed("MatText.FieldLabel");
        var pickList = new ScrollViewer { Content = _picks, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var pickColumn = new DockPanel { Width = 270, Margin = new Thickness(0, 0, 20, 0), Children = { Docked(pickHeader, Dock.Top), pickList } };
        var chartTop = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { Docked(_resetZoom, Dock.Right), _chartHint } };
        var chartColumn = new DockPanel { Children = { Docked(chartTop, Dock.Top), _chartArea } };
        _chartView = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { Docked(pickColumn, Dock.Left), chartColumn } };

        _statistics = new DataTable(
        [
            new TableColumn("Sensor", new GridLength(1, GridUnitType.Star), row => DataTable.TwoLines(ShownName((LoggedSensor)row), ((LoggedSensor)row).Hardware), MinWidth: 140),
            new TableColumn("Minimum", new GridLength(120), row => Number((LoggedSensor)row, sensor => sensor.Minimum), HorizontalAlignment.Right),
            new TableColumn("Maximum", new GridLength(120), row => Number((LoggedSensor)row, sensor => sensor.Maximum), HorizontalAlignment.Right),
            new TableColumn(T("Durchschnitt", "Average"), new GridLength(120), row => Number((LoggedSensor)row, sensor => sensor.Average), HorizontalAlignment.Right, DropOrder: 1),
        ], T("Statistik des Protokolls", "Statistics of the log"), pageSize: 100)
        {
            KeyOf = row => ((LoggedSensor)row).Key,
            EmptyText = T("Kein Sensor passt zur Suche.", "No sensor matches the search."),
        };
        _statisticsToolbar.Changed += (_, _) => ShowStatistics();
        var statistics = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { Docked(_statisticsToolbar, Dock.Top), _statistics } };

        var general = FormFields.Column(
            FormFields.Field("Name", _name, nameof(LogSession.Name)),
            FormFields.Field(T("Notiz", "Note"), _note, nameof(LogSession.Note)),
            new Border { Child = _facts, Padding = new Thickness(20, 8), Margin = new Thickness(0, 6, 0, 0) }.Themed("MatCard"));
        _tabs.ItemsSource = new[]
        {
            PageLayout.Tab(ChartTab, _chartView, scroll: false),
            PageLayout.Tab(StatisticsTab, statistics, scroll: false),
            PageLayout.Tab(GeneralTab, general),
        };
        _tabs.SelectionChanged += (_, _) => _saveButton.IsVisible = (_tabs.SelectedItem as TabItem)?.Header as string == GeneralTab;

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) =>
        {
            if (Save() is { } log)
            {
                Closed?.Invoke(this, new FormResult(F("Das Protokoll „{0}“ ist gespeichert.", "The log “{0}” is saved.", log.Name), log.Id));
            }
        };
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _exportButton.Click += async (_, _) => await ExportAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _tabs, new ActionBar { Children = { _saveButton, back, _exportButton, _deleteButton } });
    }

    /// <summary>The form was left: what to tell on the list, or null ("Zurück").</summary>
    public event EventHandler<FormResult?>? Closed;

    public LogSession? Log => _log;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public IReadOnlyList<CheckBox> SensorPicks => _pickBoxes;

    public IReadOnlyList<LineChart> Charts => _chartList;

    public Button ResetZoomButton => _resetZoom;

    public ListToolbar StatisticsToolbar => _statisticsToolbar;

    public DataTable Statistics => _statistics;

    public TextBox NameBox => _name;

    public TextBox NoteBox => _note;

    public Button SaveButton => _saveButton;

    public Button ExportButton => _exportButton;

    public Button DeleteButton => _deleteButton;

    /// <summary>The values of the log are read (off the UI thread) right now.</summary>
    public bool IsReadingSamples => _isReadingSamples;

    /// <summary>
    /// Shows a log: name, facts, statistics and the choice of sensors at once; its values (a CSV of up to gigabytes) are read off the UI thread –
    /// the chart says "Werte werden geladen …" until they are there.
    /// </summary>
    public void Load(LogSession log)
    {
        _log = log;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var running = LogService.Current?.Id == log.Id;
        _title.Text = log.Name;
        _subtitle.Text = string.Join(" · ", new[]
        {
            log.ComputerName,
            Ui.FormatDateTime(log.Start),
            running ? T("läuft noch", "still running") : log.End is null ? T("ohne Ende", "no end") : SensorFormat.Duration(log.Duration.TotalSeconds),
            F("{0} alle {1}", "{0} every {1}", Texts.Count((int)Math.Min(int.MaxValue, log.SampleCount), T("Messung", "sample"), T("Messungen", "samples")), Texts.Interval(log.IntervalMs)),
        });
        _name.Text = log.Name;
        _note.Text = log.Note;
        _facts.Facts = Facts(log, running);
        var hasSamples = LogService.HasSamples(log);
        _samples = LogSamples.Empty;
        _samplesError = null;
        _isReadingSamples = hasSamples;
        _exportButton.IsEnabled = hasSamples;
        ToolTip.SetTip(_exportButton, hasSamples ? null : F("Die Werte liegen nur auf {0}.", "The values are only on {0}.", log.ComputerName));
        _deleteButton.IsEnabled = !running;
        ToolTip.SetTip(_deleteButton, running ? T("Das Protokoll läuft noch – erst stoppen.", "The log is still running – stop it first.") : null);
        _twins = Texts.Twins(log.Sensors);
        BuildPicks(log);
        ShowCharts();
        _statisticsToolbar.Search.Text = "";
        ShowStatistics();
        SelectTab(ChartTab);
        _saveButton.IsVisible = false;
        var version = ++_loadVersion;
        if (hasSamples)
        {
            ReadSamples(log, version);
        }
    }

    /// <summary>
    /// Reads the values of the log off the UI thread and shows the charts – unless another log was opened meanwhile. (async void: started like a
    /// click; what cannot be read is said in the chart.)
    /// </summary>
    private async void ReadSamples(LogSession log, int version)
    {
        LogSamples samples;
        string? error = null;
        try
        {
            samples = await Task.Run(() => LogService.ReadSamples(log));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or OutOfMemoryException)
        {
            Core.Infrastructure.Log.Warning($"The values of log {log.Id} could not be read: {exception.Message}");
            samples = LogSamples.Empty;
            error = exception is OutOfMemoryException ? T("Die Datei ist zu groß, um sie hier zu zeigen.", "The file is too large to show here.") : exception.Message;
        }

        if (version != _loadVersion)
        {
            return;
        }

        _samples = samples;
        _samplesError = error;
        _isReadingSamples = false;
        ShowCharts();
    }

    public void SelectTab(string header) => _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().First(tab => tab.Header as string == header);

    /// <summary>Saves name and note; null when something is wrong (shown at its field).</summary>
    public LogSession? Save()
    {
        if (_log is null)
        {
            return null;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            var saved = LogService.Update(_log.Id, _name.Text ?? "", _note.Text ?? "");
            _log = saved;
            return saved;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return null;
        }
    }

    /// <summary>Writes the CSV of the log to a path (the save dialog's answer; tests) – off the UI thread, the button waits for it.</summary>
    public async Task<bool> ExportToAsync(string path)
    {
        if (_log is not { } log)
        {
            return false;
        }

        _exportButton.IsEnabled = false;
        try
        {
            await Task.Run(() => LogService.Export(log, path));
            _message.Show(F("Exportiert nach {0}.", "Exported to {0}.", path), InfoSeverity.Success, T("Ordner öffnen", "Open folder"), () => Ui.OpenExternal(System.IO.Path.GetDirectoryName(path) ?? path), "folder-open");
            return true;
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            return false;
        }
        finally
        {
            if (_log?.Id == log.Id)
            {
                _exportButton.IsEnabled = true;
            }
        }
    }

    private static List<MatFact> Facts(LogSession log, bool running)
    {
        var facts = new List<MatFact>
        {
            new("Computer", log.ComputerName),
            new(T("Beginn", "Start"), FactTime(log.Start)),
            new(T("Ende", "End"), running ? T("läuft noch", "still running") : log.End is { } end ? FactTime(end) : T("ohne Ende (ThixSense wurde beendet)", "no end (ThixSense was closed)")),
            new(T("Intervall", "Interval"), Texts.Interval(log.IntervalMs)),
            new(T("Messungen", "Samples"), Ui.FormatCount(log.SampleCount)),
            new(T("Sensoren", "Sensors"), Ui.FormatCount(log.Sensors.Count)),
        };
        facts.Add(log.FileName.Length > 0
            ? new MatFact(T("Datei", "File"), log.FileName, IsMono: true)
            : new MatFact(T("Werte", "Values"), log.Samples is not null ? T("in der Cloud (gepackt)", "in the cloud (packed)") : F("nur auf {0}", "only on {0}", log.ComputerName)));
        if (SettingsService.Get().Cloud.IsConnected)
        {
            facts.Add(new MatFact("Cloud", Texts.CloudState(log.SyncState)));
        }
        return facts;
    }

    /// <summary>A start or end of the facts: "30.11.2026, 14:32:05" in German, else the culture's date and long time.</summary>
    private static string FactTime(DateTimeOffset value) =>
        IsGerman ? value.ToLocalTime().ToString("dd.MM.yyyy, HH:mm:ss") : value.ToLocalTime().ToString("G", Culture);

    /// <summary>
    /// The choice of sensors for the chart: a box per sensor (its name with its kind when the hardware has another of the same name), the first
    /// four chosen. Each chosen sensor gets a colour of its own: the first free one of the palette, kept while it stays chosen – eight picks, eight
    /// colours, never two alike in one chart.
    /// </summary>
    private void BuildPicks(LogSession log)
    {
        _picks.Children.Clear();
        _pickBoxes.Clear();
        _pickDots.Clear();
        _pickColors.Clear();
        for (var index = 0; index < log.Sensors.Count; index++)
        {
            var sensor = log.Sensors[index];
            var sensorIndex = index;
            var dot = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = ShownName(sensor), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.Medium };
            var hardware = new TextBlock { Text = sensor.Hardware, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Faint");
            hardware.TextWrapping = TextWrapping.NoWrap;
            var box = new CheckBox
            {
                IsChecked = index < 4,
                Tag = index,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { dot, new StackPanel { Width = 200, Children = { name, hardware } } },
                },
            };
            if (index < 4)
            {
                _pickColors[index] = index % DataColors.Count;
            }

            AutomationProperties.SetName(box, $"{sensor.Hardware} – {ShownName(sensor)}");
            box.IsCheckedChanged += (_, _) =>
            {
                // never more than eight, however the box was checked
                if (box.IsChecked == true && _pickBoxes.Count(other => other.IsChecked == true) > MaxChartSensors)
                {
                    box.IsChecked = false;
                    return;
                }

                UpdatePickColor(sensorIndex, box.IsChecked == true);
                UpdatePickLimit();
                ShowCharts();
            };
            _pickBoxes.Add(box);
            _pickDots.Add(dot);
            _picks.Children.Add(box);
        }

        PaintPickDots();
        UpdatePickLimit();
    }

    /// <summary>The name of a logged sensor as the form shows it ("GPU-Kern (Temperatur)" when its hardware has another "GPU-Kern").</summary>
    private string ShownName(LoggedSensor sensor) => _twins.Contains(sensor.Key) ? Texts.WithKind(sensor.Name, sensor.Kind) : sensor.Name;

    /// <summary>A chosen sensor takes the first colour no other chosen one has; a sensor taken out gives its colour back.</summary>
    private void UpdatePickColor(int sensorIndex, bool isChosen)
    {
        if (!isChosen)
        {
            _pickColors.Remove(sensorIndex);
        }
        else if (!_pickColors.ContainsKey(sensorIndex))
        {
            _pickColors[sensorIndex] = Enumerable.Range(0, DataColors.Count).FirstOrDefault(color => !_pickColors.ContainsValue(color));
        }

        PaintPickDots();
    }

    /// <summary>The dot of a chosen sensor in its colour (the colour of its line), the others quiet.</summary>
    private void PaintPickDots()
    {
        for (var index = 0; index < _pickDots.Count; index++)
        {
            if (_pickColors.TryGetValue(index, out var color))
            {
                _pickDots[index].Fill = DataColors.Brush(color);
            }
            else
            {
                _pickDots[index].Use(Shape.FillProperty, "Mat.Border");
            }
        }
    }

    /// <summary>The colour of a chosen sensor's line and dot (tests).</summary>
    internal int? ColorOfPick(int sensorIndex) => _pickColors.TryGetValue(sensorIndex, out var color) ? color : null;

    /// <summary>At most eight sensors: the other boxes wait until one is taken out.</summary>
    private void UpdatePickLimit()
    {
        var full = _pickBoxes.Count(box => box.IsChecked == true) >= MaxChartSensors;
        foreach (var box in _pickBoxes)
        {
            box.IsEnabled = box.IsChecked == true || !full;
        }
    }

    /// <summary>One chart per unit of the chosen sensors (temperatures together, power together …); a zoom of one is a zoom of all.</summary>
    private void ShowCharts()
    {
        _chartList.Clear();
        if (_isReadingSamples || _samplesError is not null)
        {
            _chartArea.Content = _isReadingSamples
                ? PageLayout.EmptyState("file-text", T("Werte werden geladen …", "Loading values …"),
                    T("Die Werte des Protokolls werden aus seiner Datei gelesen – bei einem langen Protokoll dauert das einen Moment.",
                        "The values of the log are read from its file – for a long log this takes a moment."))
                : PageLayout.EmptyState("alert", T("Die Werte lassen sich nicht lesen", "The values cannot be read"), _samplesError ?? "");
            _resetZoom.IsVisible = false;
            _chartHint.IsVisible = false;
            return;
        }

        if (_log is null || _samples.Times.Count == 0)
        {
            var computer = _log?.ComputerName ?? "";
            _chartArea.Content = PageLayout.EmptyState("file-text",
                _log is null || LogService.HasSamples(_log) ? T("Noch keine Werte", "No values yet") : F("Die Werte liegen nur auf {0}", "The values are only on {0}", computer),
                _log is null || LogService.HasSamples(_log)
                    ? T("Das Protokoll hat noch keine Messung.", "The log has no sample yet.")
                    : F("Das Protokoll war zu groß, um seine Werte mit der Cloud zu teilen. Diagramm und Export gibt es auf {0}; die Statistik ist hier.",
                        "The log was too large to share its values with the cloud. The chart and export are on {0}; the statistics are here.", computer));
            _resetZoom.IsVisible = false;
            _chartHint.IsVisible = false;
            return;
        }

        var chosen = _pickBoxes.Where(box => box.IsChecked == true).Select(box => (int)box.Tag!).Where(index => index < _samples.Series.Count).ToList();
        if (chosen.Count == 0)
        {
            _chartArea.Content = PageLayout.EmptyState("bar-chart", T("Kein Sensor gewählt", "No sensor chosen"), T("Wähle links bis zu acht Sensoren für das Diagramm.", "Choose up to eight sensors on the left for the chart."));
            _resetZoom.IsVisible = false;
            _chartHint.IsVisible = false;
            return;
        }

        var groups = chosen.GroupBy(index => ChartScale.For(_samples.Series[index].Sensor.Kind, 0).Unit).ToList();
        foreach (var group in groups)
        {
            var largest = group.SelectMany(index => _samples.Series[index].Values).Where(double.IsFinite).Select(Math.Abs).DefaultIfEmpty(0).Max();
            var scale = ChartScale.For(_samples.Series[group.First()].Sensor.Kind, largest);
            var chart = new LineChart
            {
                IsZoomable = true,
                Unit = scale.Unit,
                Floor = scale.Floor,
                Ceiling = scale.Ceiling,
                MinHeight = 150,
                Margin = new Thickness(0, 0, 0, 10),
                Series = group.Select(index => new ChartSeries(ShownName(_samples.Series[index].Sensor), _pickColors.GetValueOrDefault(index), _samples.Times,
                    _samples.Series[index].Values.Select(scale.ToChart).ToList(), scale.Format)).ToList(),
            };
            chart.ZoomChanged += (sender, _) =>
            {
                foreach (var other in _chartList.Where(other => other != sender))
                {
                    other.FollowZoom((LineChart)sender!);
                }

                _resetZoom.IsVisible = _chartList.Any(item => item.IsZoomed);
            };
            _chartList.Add(chart);
        }

        // up to three charts share the height; more scroll, each of a readable height
        if (_chartList.Count <= 3)
        {
            var rows = new Grid();
            foreach (var chart in _chartList)
            {
                rows.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
                Grid.SetRow(chart, rows.RowDefinitions.Count - 1);
                rows.Children.Add(chart);
            }

            _chartArea.Content = rows;
        }
        else
        {
            var column = new StackPanel();
            foreach (var chart in _chartList)
            {
                chart.Height = 200;
                column.Children.Add(chart);
            }

            _chartArea.Content = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        }

        _resetZoom.IsVisible = false;
        _chartHint.IsVisible = true;
    }

    private void ShowStatistics()
    {
        var sensors = _log?.Sensors ?? [];
        _statistics.Items = sensors.Where(sensor => _statisticsToolbar.Matches(sensor.Name, sensor.Hardware, SensorFormat.KindName(sensor.Kind))).Cast<object>().ToList();
    }

    private static TextBlock Number(LoggedSensor sensor, Func<LoggedSensor, double> value)
    {
        var reference = Math.Max(Math.Abs(sensor.Maximum), Math.Abs(sensor.Minimum));
        var text = DataTable.Text(SensorFormat.ValueScaled(sensor.Kind, value(sensor), reference));
        text.FontFeatures = Ui.TabularFigures;
        return text;
    }

    private async Task ExportAsync()
    {
        if (_log is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("CSV exportieren", "Export CSV"),
            SuggestedFileName = $"{string.Concat(_log.Name.Select(character => System.IO.Path.GetInvalidFileNameChars().Contains(character) ? '-' : character))}.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType(T("CSV-Datei", "CSV file")) { Patterns = ["*.csv"] }],
            ShowOverwritePrompt = true,
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await ExportToAsync(path);
        }
    }

    private async Task DeleteAsync()
    {
        if (_log is not { } log)
        {
            return;
        }

        var where = log.FileName.Length > 0 ? T(" und seine CSV-Datei auf diesem Computer", " and its CSV file on this computer") : "";
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Protokoll löschen?", "Delete log?"),
                F("Das Protokoll „{0}“{1} wird gelöscht – mit MatCloud auf allen deinen Computern.", "The log “{0}”{1} will be deleted – with MatCloud on all your computers.", log.Name, where),
                T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            LogService.Delete(log.Id);
            Closed?.Invoke(this, new FormResult(F("Das Protokoll „{0}“ ist gelöscht.", "The log “{0}” is deleted.", log.Name), null));
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }
}
