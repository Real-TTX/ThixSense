using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// "Protokolle": the running log as a card on top (name, duration, samples, Öffnen, Stoppen), the logs of every computer of the account below it –
/// toolbar (search, filter Computer, order), the table (name, computer, start, duration, samples, sensors; "nur auf &lt;Computer&gt;" when its
/// values are not here) and the actions "Protokoll starten …" (<see cref="LogStartForm"/>), "Öffnen" (<see cref="LogForm"/>), "Ordner öffnen".
/// </summary>
public sealed class LogsPage : UserControl, ISensePage
{
    private const string AllComputers = "Alle Computer";
    private static readonly string[] Sorts = ["Neueste zuerst", "Älteste zuerst", "Nach Name", "Nach Dauer"];

    private readonly ListToolbar _toolbar = new("Protokolle durchsuchen", [AllComputers], Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Border _running;
    private readonly TextBlock _runningName = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _runningDetail = new() { FontFeatures = Ui.TabularFigures };
    private readonly Button _startButton = PageLayout.Primary("play", "Protokoll starten …");
    private readonly Button _openButton = PageLayout.Button("file-text", "Öffnen");
    private readonly Button _folderButton = PageLayout.Button("folder-open", "Ordner öffnen");
    private readonly Control _listView;
    private readonly LogForm _form = new();
    private readonly LogStartForm _startForm = new();
    private IReadOnlyList<LogSession> _logs = [];
    private HashSet<Guid> _withValues = [];
    private List<(Guid Id, string Name)> _computers = [];
    private bool _isLoading;
    private bool _isReloadWanted;
    private bool _isDirty = true;
    private Guid? _selectAfterLoad;

    public LogsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn("Protokoll", new GridLength(3, GridUnitType.Star), row => DataTable.TwoLines(((LogSession)row).Name, ((LogSession)row).Note, "file-text"), MinWidth: 160),
            new TableColumn("Computer", new GridLength(2, GridUnitType.Star), row => ComputerCell((LogSession)row), MinWidth: 100),
            new TableColumn("Beginn", new GridLength(140), row => DataTable.Text(Ui.FormatDateTime(((LogSession)row).Start), muted: true)),
            new TableColumn("Dauer", new GridLength(110), row => DataTable.Text(DurationText((LogSession)row), muted: true), HorizontalAlignment.Right,
                DropOrder: 3),
            new TableColumn("Messungen", new GridLength(100), row => DataTable.Text(LogService.Current?.Id == ((LogSession)row).Id ? "–" : Ui.FormatCount(((LogSession)row).SampleCount), muted: true),
                HorizontalAlignment.Right, DropOrder: 2),
            new TableColumn("Sensoren", new GridLength(84), row => DataTable.Text(Ui.FormatCount(((LogSession)row).Sensors.Count), muted: true), HorizontalAlignment.Right,
                DropOrder: 1),
        ], "Protokolle")
        {
            KeyOf = row => ((LogSession)row).Id,
            EmptyText = "Noch keine Protokolle. „Protokoll starten …“ schreibt die Werte der Sensoren in eine CSV-Datei – für Diagramme, Statistik und zum Vergleichen.",
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowForm((LogSession)row);

        _running = BuildRunningCard();
        _form.Closed += (_, result) => Back(result);
        _startForm.Closed += (_, result) => Back(result);
        _startButton.Click += (_, _) => ShowStart();
        _openButton.Click += (_, _) =>
        {
            if (Selected() is { } log)
            {
                ShowForm(log);
            }
        };
        _folderButton.Click += (_, _) => OpenFolder();
        ToolTip.SetTip(_folderButton, "Der Ordner mit den CSV-Dateien dieses Computers");
        _toolbar.Changed += (_, _) => Show();
        _listView = PageLayout.List("Protokolle",
            "Protokolle schreiben die Werte der Sensoren in eine CSV-Datei. Mit ThixCloud siehst du auch die Protokolle deiner anderen Computer – kleine samt ihren Werten.",
            _toolbar, _message, _table, new ActionBar { Children = { _startButton, _openButton, _folderButton } }, _count, _running);
        Content = _listView;

        // A change of the logs (here, or many at once from the cloud) loads the list again – once for many, and only while it is on screen.
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Log)
            {
                Ui.Post(OnLogsChanged);
            }
        };
        LogService.RunningChanged += (_, _) => Ui.Post(UpdateRunning);
        HubFollower.Attach(_listView, _ => UpdateRunning());
        _listView.AttachedToVisualTree += (_, _) =>
        {
            if (_isDirty)
            {
                Reload();
            }
        };
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    public LogForm Form => _form;

    public LogStartForm StartForm => _startForm;

    /// <summary>The card of the running log (hidden while none runs).</summary>
    public Border RunningCard => _running;

    public string RunningText => $"{_runningName.Text} · {_runningDetail.Text}";

    /// <summary>"Stoppen" on the card of the running log.</summary>
    public Button RunningStopButton { get; } = new Button { Content = new IconLabel { Icon = "stop", Text = "Stoppen" } }.Themed("MatButton.Warning");

    public Button StartButton => _startButton;

    public Button OpenButton => _openButton;

    public Button FolderButton => _folderButton;

    public IReadOnlyList<LogSession> Logs => _logs;

    /// <summary>The list is read (off the UI thread) right now.</summary>
    public bool IsLoading => _isLoading;

    /// <summary>How often the list was read (tests: many changes in a row read it once or twice, not once each).</summary>
    internal int Loads { get; private set; }

    public void Refresh()
    {
        if (Content == _listView)
        {
            Reload();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Reload();
    }

    /// <summary>The detail of a log (the notification "gespeichert", the title bar).</summary>
    public void ShowLog(Guid id)
    {
        if (LogService.Get(id) is { } log)
        {
            ShowForm(log);
        }
        else
        {
            ShowList();
        }
    }

    /// <summary>The small form that starts a log.</summary>
    public void ShowStart()
    {
        Content = _startForm;
        _startForm.Load();
    }

    /// <summary>"Ordner öffnen": the folder of the CSV files (made when it is not there yet).</summary>
    public void OpenFolder()
    {
        try
        {
            Ui.OpenExternal(LogService.EnsureFolder());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _message.Show($"Der Ordner der Protokolle lässt sich nicht anlegen: {exception.Message}", InfoSeverity.Error);
        }
    }

    /// <summary>"12 Min. 3 s", "läuft" for the running log, "–" for a log that ended without its end.</summary>
    internal static string DurationText(LogSession log) =>
        LogService.Current?.Id == log.Id ? "läuft" : log.End is null ? "–" : SensorFormat.Duration(log.Duration.TotalSeconds);

    private Control ComputerCell(LogSession log)
    {
        var name = DataTable.Text(log.ComputerId == ComputerService.ThisComputerId ? $"{log.ComputerName} (dieser)" : log.ComputerName);
        if (_withValues.Contains(log.Id))
        {
            return name;
        }

        var badge = DataTable.Badge($"nur auf {log.ComputerName}");
        ToolTip.SetTip(badge, $"Die Werte sind zu groß für die Cloud: Diagramm, Statistik der Werte und Export gibt es nur auf {log.ComputerName}.");
        return new StackPanel { Spacing = 3, Children = { name, badge } };
    }

    private Border BuildRunningCard()
    {
        var dot = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center }.Use(Shape.FillProperty, "Mat.Danger");
        var title = new TextBlock { Text = "Protokoll läuft", VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
        title.TextWrapping = TextWrapping.NoWrap;
        _runningDetail.Themed("MatText.Muted");
        _runningDetail.TextWrapping = TextWrapping.NoWrap;
        var open = PageLayout.Button("arrow-right", "Öffnen");
        open.Click += (_, _) =>
        {
            if (LogService.Current is { } log)
            {
                ShowForm(log);
            }
        };
        var stop = RunningStopButton;
        stop.Click += async (_, _) => await StopRunningAsync();
        AutomationProperties.SetName(stop, "Protokoll stoppen");
        var text = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, title } }, _runningName, _runningDetail },
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { open, stop } };
        DockPanel.SetDock(buttons, Dock.Right);
        return new Border { Padding = new Thickness(18, 14), IsVisible = false, Child = new DockPanel { Children = { buttons, text } } }.Themed("MatCard");
    }

    /// <summary>"Stoppen" on the card: the log is closed, read and packed off the UI thread; the button waits for it.</summary>
    private async Task StopRunningAsync()
    {
        RunningStopButton.IsEnabled = false;
        try
        {
            if (await LogActions.StopAsync() is { } log)
            {
                var id = log.Id;
                _message.Show($"Das Protokoll „{log.Name}“ ist gespeichert ({Texts.Count((int)log.SampleCount, "Messung", "Messungen")}).", InfoSeverity.Success,
                    "Öffnen", () => ShowLog(id));
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            RunningStopButton.IsEnabled = true;
        }
    }

    private void UpdateRunning()
    {
        if (LogService.Current is not { } log)
        {
            _running.IsVisible = false;
            _startButton.IsEnabled = !AccessPolicy.IsLoggingDisabled;
            return;
        }

        _running.IsVisible = true;
        _startButton.IsEnabled = false;
        _runningName.Text = log.Name;
        var elapsed = AppClock.UtcNow - log.Start;
        _runningDetail.Text = $"{Ui.FormatDuration(elapsed)} · {Texts.Count((int)log.SampleCount, "Messung", "Messungen")} · " +
                              $"{Texts.Count(log.Sensors.Count, "Sensor", "Sensoren")} alle {Texts.Interval(log.IntervalMs)}";
    }

    private void Back(FormResult? result)
    {
        ShowList();
        if (result is null)
        {
            _message.Hide();
            return;
        }

        _message.Show(result.Message, InfoSeverity.Success);
        _selectAfterLoad = result.Select;
        SelectWanted();
    }

    /// <summary>
    /// A change of the logs: the list follows while it is on screen, else when it comes on screen again (shown again, or the window back from the
    /// tray: <see cref="Refresh"/>).
    /// </summary>
    private void OnLogsChanged()
    {
        if (Content == _listView && _listView.GetVisualRoot() is Window { IsVisible: true })
        {
            Reload(afterChange: true);
            return;
        }

        _isDirty = true;
    }

    /// <summary>
    /// Reads the list again (async void: an entry point like a click; an unexpected error goes to the app's handler). Without a change of the logs
    /// (the page shown, F5) a read that runs already is enough.
    /// </summary>
    private async void Reload(bool afterChange = false) => await LoadAsync(afterChange);

    /// <summary>
    /// Reads the logs off the UI thread (the store and whether each log's values are here) and shows them; a change that comes while one read runs
    /// is taken up by one more read after it, so a sync of thirty logs reads the list twice, not thirty times.
    /// </summary>
    private async Task LoadAsync(bool afterChange)
    {
        _isDirty = false;
        if (_isLoading)
        {
            _isReloadWanted |= afterChange;
            return;
        }

        _isLoading = true;
        try
        {
            do
            {
                _isReloadWanted = false;
                Loads++;
                var (logs, withValues) = await Task.Run(ReadLogs);
                Show(logs, withValues);
            }
            while (_isReloadWanted);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private static (IReadOnlyList<LogSession> Logs, HashSet<Guid> WithValues) ReadLogs()
    {
        var logs = LogService.List();
        return (logs, logs.Where(LogService.HasSamples).Select(log => log.Id).ToHashSet());
    }

    private void Show(IReadOnlyList<LogSession> logs, HashSet<Guid> withValues)
    {
        _logs = logs;
        _withValues = withValues;
        var thisId = ComputerService.ThisComputerId;
        _computers = _logs.GroupBy(log => log.ComputerId).Select(group => (group.Key, group.First().ComputerName))
            .OrderByDescending(item => item.Key == thisId).ThenBy(item => item.ComputerName, StringComparer.CurrentCultureIgnoreCase).ToList();
        _toolbar.SetChoices(_toolbar.Filter!, [AllComputers, .. _computers.Select(item => item.Id == thisId ? $"{item.Name} (dieser)" : item.Name)]);
        UpdateRunning();
        Show();
        SelectWanted();
    }

    /// <summary>The log a form came back with (saved, started) is selected once the list has it.</summary>
    private void SelectWanted()
    {
        if (_selectAfterLoad is { } id && _logs.FirstOrDefault(log => log.Id == id) is { } log)
        {
            _selectAfterLoad = null;
            _table.SelectedItem = log;
        }
    }

    private void Show()
    {
        IEnumerable<LogSession> shown = _logs.Where(log => _toolbar.Matches(log.Name, log.Note, log.ComputerName));
        if (_toolbar.FilterIndex > 0 && _toolbar.FilterIndex - 1 < _computers.Count)
        {
            var computer = _computers[_toolbar.FilterIndex - 1].Id;
            shown = shown.Where(log => log.ComputerId == computer);
        }

        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(log => log.Start),
            2 => shown.OrderBy(log => log.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => shown.OrderByDescending(log => log.Duration),
            _ => shown.OrderByDescending(log => log.Start),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _logs.Count ? Texts.Count(_logs.Count, "Protokoll", "Protokolle") : $"{list.Count} von {Texts.Count(_logs.Count, "Protokoll", "Protokollen")}";
        UpdateActions();
    }

    private void ShowForm(LogSession log)
    {
        Content = _form;
        _form.Load(log);
    }

    private LogSession? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as LogSession : null;

    private void UpdateActions() => _openButton.IsEnabled = Selected() is not null;
}
