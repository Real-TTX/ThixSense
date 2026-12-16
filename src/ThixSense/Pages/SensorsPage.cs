using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// "Sensoren": the sensor table (<see cref="SensorTree"/>) with the toolbar above it – search, filter Hardware and Art, "Nur Favoriten",
/// "Ausgeblendete zeigen", the order and the density "Kompakt" – and the actions below: "Statistik zurücksetzen", "Protokoll starten" /
/// "stoppen", "Kompaktansicht". A row opens the sensor (<see cref="SensorDetailView"/>); its star and its menu change the preferences through
/// <see cref="SensorPreferenceService"/>. The table follows the hub while the page is on screen.
/// </summary>
public sealed class SensorsPage : UserControl, ISensePage
{
    private static string AllHardware => T("Alle Hardware", "All hardware");
    private static string AllKinds => T("Alle Arten", "All types");
    private static string[] Sorts => [T("Reihenfolge der Quelle", "Order of the source"), T("Nach Name", "By name"), T("Nach Art", "By type")];

    private readonly ListToolbar _toolbar = new(T("Sensoren durchsuchen", "Search sensors"), [AllHardware], Sorts);
    private readonly ComboBox _kindFilter;
    private readonly CheckBox _onlyFavorites;
    private readonly CheckBox _showHidden;
    private readonly CheckBox _density = new() { Content = T("Kompakt", "Compact") };
    private readonly SensorTree _tree = new(T("Sensoren", "Sensors"));
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _resetButton = PageLayout.Button("restore", T("Statistik zurücksetzen", "Reset statistics"));
    private readonly Button _logButton = PageLayout.Button("play", T("Protokoll starten", "Start log"));
    private readonly Button _compactButton = PageLayout.Button("tv", T("Kompaktansicht", "Compact view"));
    private readonly Control _listView;
    private readonly SensorDetailView _detail = new();
    private List<HardwareInfo> _hardwareChoices = [];
    private long _filtersVersion = -1;

    public SensorsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _kindFilter = _toolbar.AddFilter(T("Art", "Type"), [AllKinds], 150);
        _onlyFavorites = _toolbar.AddToggle(T("Nur Favoriten", "Only favorites"), afterSort: true);
        _showHidden = _toolbar.AddToggle(T("Ausgeblendete zeigen", "Show hidden"), afterSort: true);
        _toolbar.Search.Width = 230;
        _density.IsChecked = SettingsService.Get().SensorTable.IsCompact;
        ToolTip.SetTip(_density, T("Enge Zeilen wie im Sensorfenster von HWiNFO", "Tight rows like the sensor window of HWiNFO"));
        _density.IsCheckedChanged += (_, _) =>
        {
            var compact = _density.IsChecked == true;
            SettingsService.RememberSensorTable(table => table with { IsCompact = compact });
            _tree.IsCompactDensity = compact;
        };
        _toolbar.AddExtra(_density);
        _tree.IsCompactDensity = _density.IsChecked == true;
        _toolbar.Changed += (_, _) => Rebuild();
        _tree.Filter = Matches;
        _tree.Order = Order;
        _tree.ActionRequested += (_, request) => Act(request);

        _resetButton.Click += (_, _) => ResetStatistics();
        _logButton.Click += async (_, _) => await ToggleLogAsync();
        _compactButton.Click += (_, _) => Compact.CompactWindow.Toggle();
        ToolTip.SetTip(_resetButton, T("Minimum, Maximum und Durchschnitt beginnen neu", "Minimum, maximum and average start over"));
        var actions = new ActionBar { Children = { _resetButton, _logButton, _compactButton } };
        _listView = PageLayout.List(T("Sensoren", "Sensors"),
            T("Jeder Sensor dieses Computers mit aktuellem Wert, Minimum, Maximum und Durchschnitt. Ein Klick öffnet seinen Verlauf; mit dem Stern wird er ein Favorit.",
                "Every sensor of this computer with its current value, minimum, maximum and average. A click opens its history; the star makes it a favorite."),
            _toolbar, _message, _tree, actions, _count);
        _detail.Closed += (_, _) => ShowList();
        Content = _listView;

        Follower = HubFollower.Attach(_listView, OnTick);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Preferences)
            {
                Ui.Post(Rebuild);
            }
        };
        LogService.RunningChanged += (_, _) => Ui.Post(UpdateLogButton);
        UpdateLogButton();
    }

    public SensorTree Tree => _tree;

    /// <summary>What follows the hub while the table is on screen (tests: the updates it ran).</summary>
    internal HubFollower Follower { get; }

    public ListToolbar Toolbar => _toolbar;

    public ComboBox HardwareFilter => _toolbar.Filter!;

    public ComboBox KindFilter => _kindFilter;

    public CheckBox OnlyFavorites => _onlyFavorites;

    public CheckBox ShowHidden => _showHidden;

    public CheckBox CompactDensity => _density;

    public InfoBar Message => _message;

    public string CountText => _count.Text ?? "";

    public Button ResetButton => _resetButton;

    public Button LogButton => _logButton;

    public Button CompactButton => _compactButton;

    public SensorDetailView Detail => _detail;

    /// <summary>Whether the detail of a sensor is shown (not the table).</summary>
    public bool IsDetailShown => Content == _detail;

    public void Refresh()
    {
        if (Content == _listView)
        {
            Rebuild();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Rebuild();
    }

    /// <summary>The table filtered to the favourites or to a piece of hardware (the overview's links); everything else as it was.</summary>
    public void Filter(bool onlyFavorites, string? hardwareKey)
    {
        ShowList();
        UpdateFilterChoices(SensorHub.Current.Catalog);
        _onlyFavorites.IsChecked = onlyFavorites;
        _toolbar.Search.Text = "";
        _kindFilter.SelectedIndex = 0;
        var index = hardwareKey is null ? -1 : _hardwareChoices.FindIndex(hardware => hardware.Key == hardwareKey);
        HardwareFilter.SelectedIndex = index + 1;
    }

    /// <summary>Opens a sensor (a row, a favourite of the overview, the compact view); <paramref name="tab"/> chooses its tab.</summary>
    public bool ShowDetail(string key, string? tab = null)
    {
        if (SensorHub.Current.Catalog.Find(key) is not { } sensor)
        {
            ShowList();
            _message.Show(T("Diesen Sensor gibt es auf diesem Computer gerade nicht.", "This sensor does not exist on this computer right now."), InfoSeverity.Warning);
            return false;
        }

        Content = _detail;
        _detail.Load(sensor, tab);
        return true;
    }

    private void OnTick(SensorSnapshot snapshot)
    {
        if (snapshot.Catalog.Version != _filtersVersion)
        {
            UpdateFilterChoices(snapshot.Catalog);
        }

        _tree.EmptyText = snapshot.Catalog.Sensors.Count == 0 ? snapshot.Status.Message : T("Kein Sensor passt zur Suche oder zum Filter.", "No sensor matches the search or the filter.");
        var built = _tree.BuildCount;
        _tree.Show(snapshot);
        if (_tree.BuildCount != built)
        {
            UpdateCount();
        }
    }

    private void Rebuild()
    {
        var snapshot = SensorHub.Current;
        UpdateFilterChoices(snapshot.Catalog);
        _tree.Rebuild(snapshot);
        UpdateCount();
    }

    /// <summary>The hardware and kinds of the catalog in the filters (the chosen ones stay when they are still there).</summary>
    private void UpdateFilterChoices(SensorCatalog catalog)
    {
        _filtersVersion = catalog.Version;
        var keys = catalog.Hardware.Select(hardware => hardware.Key).ToHashSet();
        _hardwareChoices = catalog.Hardware.Where(hardware => hardware.ParentKey is null || !keys.Contains(hardware.ParentKey))
            .SelectMany(top => new[] { top }.Concat(catalog.Hardware.Where(child => child.ParentKey == top.Key))).ToList();
        _toolbar.SetChoices(HardwareFilter, [AllHardware, .. _hardwareChoices.Select(hardware => hardware.Name)]);
        _toolbar.SetChoices(_kindFilter, [AllKinds, .. catalog.Sensors.Select(sensor => sensor.Kind).Distinct().Order().Select(SensorFormat.KindName).Distinct()]);
    }

    private bool Matches(SensorInfo sensor)
    {
        var preference = SensorPreferenceService.Of(sensor.Key);
        if (preference.IsHidden && _showHidden.IsChecked != true)
        {
            return false;
        }

        if (_onlyFavorites.IsChecked == true && !preference.IsFavorite)
        {
            return false;
        }

        var catalog = SensorHub.Current.Catalog;
        var hardware = catalog.FindHardware(sensor.HardwareKey);
        if (HardwareFilter.SelectedIndex > 0 && HardwareFilter.SelectedIndex - 1 < _hardwareChoices.Count)
        {
            var chosen = _hardwareChoices[HardwareFilter.SelectedIndex - 1].Key;
            if (sensor.HardwareKey != chosen && hardware?.ParentKey != chosen)
            {
                return false;
            }
        }

        if (_kindFilter.SelectedIndex > 0 && _kindFilter.SelectedItem as string != SensorFormat.KindName(sensor.Kind))
        {
            return false;
        }

        return _toolbar.Matches(SensorPreferenceService.DisplayName(sensor), sensor.Name, hardware?.Name, SensorFormat.KindName(sensor.Kind));
    }

    private IEnumerable<SensorInfo> Order(IEnumerable<SensorInfo> sensors) => _toolbar.SortIndex switch
    {
        1 => sensors.OrderBy(SensorPreferenceService.DisplayName, StringComparer.CurrentCultureIgnoreCase),
        2 => sensors.OrderBy(sensor => SensorFormat.KindName(sensor.Kind), StringComparer.CurrentCultureIgnoreCase).ThenBy(sensor => sensor.Order),
        _ => sensors.OrderBy(sensor => sensor.Order),
    };

    private void UpdateCount()
    {
        var catalog = SensorHub.Current.Catalog;
        var all = catalog.Sensors.Count;
        var shown = _tree.Rows.Count;
        var hidden = catalog.Sensors.Count(sensor => SensorPreferenceService.Of(sensor.Key).IsHidden);
        var total = Texts.Count(all, T("Sensor", "sensor"), T("Sensoren", "sensors"));
        _count.Text = (shown == all ? total : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(shown), total))
                      + (hidden > 0 && _showHidden.IsChecked != true ? F(" · {0} ausgeblendet", " · {0} hidden", Ui.FormatCount(hidden)) : "");
    }

    private void UpdateLogButton()
    {
        var running = LogService.IsRunning;
        ((IconLabel)_logButton.Content!).Icon = running ? "stop" : "play";
        ((IconLabel)_logButton.Content!).Text = running ? T("Protokoll stoppen", "Stop log") : T("Protokoll starten", "Start log");
        _logButton.IsEnabled = running || !AccessPolicy.IsLoggingDisabled;
    }

    private void ResetStatistics()
    {
        SensorHub.ResetStatistics();
        _message.Show(T("Minimum, Maximum und Durchschnitt beginnen jetzt neu.", "Minimum, maximum and average start over now."), InfoSeverity.Success);
    }

    /// <summary>"Protokoll starten" / "stoppen": the file work off the UI thread, the button waits for it.</summary>
    private async Task ToggleLogAsync()
    {
        _logButton.IsEnabled = false;
        try
        {
            if (LogService.IsRunning)
            {
                if (await LogActions.StopAsync() is { } log)
                {
                    var id = log.Id;
                    _message.Show(F("Das Protokoll „{0}“ ist gespeichert ({1}).", "The log “{0}” is saved ({1}).", log.Name,
                            Texts.Count((int)log.SampleCount, T("Messung", "sample"), T("Messungen", "samples"))), InfoSeverity.Success,
                        T("Öffnen", "Open"), () => (Ui.WindowOf(this) as MainWindow)?.ShowLog(id));
                }
            }
            else
            {
                var log = await LogActions.StartAsync();
                _message.Show(F("Das Protokoll läuft: {0} alle {1}. Es endet mit „Protokoll stoppen“.", "The log is running: {0} every {1}. It ends with “Stop log”.",
                        Texts.Count(log.Sensors.Count, T("Sensor", "sensor"), T("Sensoren", "sensors")), Texts.Interval(log.IntervalMs)),
                    InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            UpdateLogButton();
        }
    }

    private async void Act(SensorActionRequest request)
    {
        var sensor = request.Sensor;
        var preference = SensorPreferenceService.Of(sensor.Key);
        var name = SensorPreferenceService.DisplayName(sensor);
        try
        {
            switch (request.Action)
            {
                case SensorAction.Open:
                    ShowDetail(sensor.Key);
                    break;
                case SensorAction.Rename:
                    ShowDetail(sensor.Key, SensorDetailView.SettingsTab);
                    _detail.FocusName();
                    break;
                case SensorAction.Favorite:
                    SensorPreferenceService.SetFavorite(sensor.Key, !preference.IsFavorite);
                    break;
                case SensorAction.Tray:
                    SensorPreferenceService.Set(sensor.Key, preference with { ShowInTray = !preference.ShowInTray });
                    _message.Show(preference.ShowInTray
                        ? F("„{0}“ steht nicht mehr im Infobereich.", "“{0}” is no longer in the notification area.", name)
                        : F("„{0}“ steht jetzt im Infobereich.", "“{0}” is now in the notification area.", name), InfoSeverity.Success);
                    break;
                case SensorAction.Hide:
                    SensorPreferenceService.Set(sensor.Key, preference with { IsHidden = !preference.IsHidden });
                    if (!preference.IsHidden)
                    {
                        _message.Show(F("„{0}“ ist ausgeblendet – auch in neuen Protokollen. „Ausgeblendete zeigen“ zeigt ihn wieder.",
                                "“{0}” is hidden – also in new logs. “Show hidden” shows it again.", name), InfoSeverity.Info, T("Rückgängig", "Undo"),
                            () => Act(new SensorActionRequest(SensorAction.Hide, sensor)), "restore");
                    }
                    else
                    {
                        _message.Hide();
                    }

                    break;
                case SensorAction.Alert:
                    (Ui.WindowOf(this) as MainWindow)?.ShowNewAlert(sensor.Key);
                    break;
                case SensorAction.Copy:
                    await Ui.CopyTextAsync(this, CopyText(sensor));
                    _message.Show(F("„{0}“ ist in der Zwischenablage.", "“{0}” is on the clipboard.", name), InfoSeverity.Success);
                    break;
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>"Core (Tctl/Tdie): 54 °C (Min. 38 °C, Max. 71 °C, Ø 52 °C)".</summary>
    internal static string CopyText(SensorInfo sensor)
    {
        var name = Texts.SensorPath(sensor, SensorHub.Current.Catalog);
        if (SensorHub.Current.StatsOf(sensor.Key) is not { } stats)
        {
            return $"{name}: –";
        }

        var reference = Math.Max(Math.Abs(stats.Maximum), Math.Abs(stats.Minimum));
        string Value(double value) => SensorFormat.ValueScaled(sensor.Kind, value, reference);
        return F("{0}: {1} (Min. {2}, Max. {3}, Ø {4})", "{0}: {1} (Min {2}, Max {3}, Avg {4})", name, Value(stats.Current), Value(stats.Minimum), Value(stats.Maximum),
            Value(stats.Average));
    }
}
