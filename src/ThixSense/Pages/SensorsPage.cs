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
    private const string AllHardware = "Alle Hardware";
    private const string AllKinds = "Alle Arten";
    private static readonly string[] Sorts = ["Reihenfolge der Quelle", "Nach Name", "Nach Art"];

    private readonly ListToolbar _toolbar = new("Sensoren durchsuchen", [AllHardware], Sorts);
    private readonly ComboBox _kindFilter;
    private readonly CheckBox _onlyFavorites;
    private readonly CheckBox _showHidden;
    private readonly CheckBox _density = new() { Content = "Kompakt" };
    private readonly SensorTree _tree = new("Sensoren");
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _resetButton = PageLayout.Button("restore", "Statistik zurücksetzen");
    private readonly Button _logButton = PageLayout.Button("play", "Protokoll starten");
    private readonly Button _compactButton = PageLayout.Button("tv", "Kompaktansicht");
    private readonly Control _listView;
    private readonly SensorDetailView _detail = new();
    private List<HardwareInfo> _hardwareChoices = [];
    private long _filtersVersion = -1;

    public SensorsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _kindFilter = _toolbar.AddFilter("Art", [AllKinds], 150);
        _onlyFavorites = _toolbar.AddToggle("Nur Favoriten", afterSort: true);
        _showHidden = _toolbar.AddToggle("Ausgeblendete zeigen", afterSort: true);
        _toolbar.Search.Width = 230;
        _density.IsChecked = SettingsService.Get().SensorTable.IsCompact;
        ToolTip.SetTip(_density, "Enge Zeilen wie im Sensorfenster von HWiNFO");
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
        ToolTip.SetTip(_resetButton, "Minimum, Maximum und Durchschnitt beginnen neu");
        var actions = new ActionBar { Children = { _resetButton, _logButton, _compactButton } };
        _listView = PageLayout.List("Sensoren",
            "Jeder Sensor dieses Computers mit aktuellem Wert, Minimum, Maximum und Durchschnitt. Ein Klick öffnet seinen Verlauf; mit dem Stern wird er ein Favorit.",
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
            _message.Show("Diesen Sensor gibt es auf diesem Computer gerade nicht.", InfoSeverity.Warning);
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

        _tree.EmptyText = snapshot.Catalog.Sensors.Count == 0 ? snapshot.Status.Message : "Kein Sensor passt zur Suche oder zum Filter.";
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
        _count.Text = (shown == all ? Texts.Count(all, "Sensor", "Sensoren") : $"{Ui.FormatCount(shown)} von {Texts.Count(all, "Sensor", "Sensoren")}")
                      + (hidden > 0 && _showHidden.IsChecked != true ? $" · {Ui.FormatCount(hidden)} ausgeblendet" : "");
    }

    private void UpdateLogButton()
    {
        var running = LogService.IsRunning;
        ((IconLabel)_logButton.Content!).Icon = running ? "stop" : "play";
        ((IconLabel)_logButton.Content!).Text = running ? "Protokoll stoppen" : "Protokoll starten";
        _logButton.IsEnabled = running || !AccessPolicy.IsLoggingDisabled;
    }

    private void ResetStatistics()
    {
        SensorHub.ResetStatistics();
        _message.Show("Minimum, Maximum und Durchschnitt beginnen jetzt neu.", InfoSeverity.Success);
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
                    _message.Show($"Das Protokoll „{log.Name}“ ist gespeichert ({Texts.Count((int)log.SampleCount, "Messung", "Messungen")}).", InfoSeverity.Success,
                        "Öffnen", () => (Ui.WindowOf(this) as MainWindow)?.ShowLog(id));
                }
            }
            else
            {
                var log = await LogActions.StartAsync();
                _message.Show($"Das Protokoll läuft: {Texts.Count(log.Sensors.Count, "Sensor", "Sensoren")} alle {Texts.Interval(log.IntervalMs)}. Es endet mit „Protokoll stoppen“.",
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
                    _message.Show(preference.ShowInTray ? $"„{name}“ steht nicht mehr im Infobereich." : $"„{name}“ steht jetzt im Infobereich.", InfoSeverity.Success);
                    break;
                case SensorAction.Hide:
                    SensorPreferenceService.Set(sensor.Key, preference with { IsHidden = !preference.IsHidden });
                    if (!preference.IsHidden)
                    {
                        _message.Show($"„{name}“ ist ausgeblendet – auch in neuen Protokollen. „Ausgeblendete zeigen“ zeigt ihn wieder.", InfoSeverity.Info, "Rückgängig",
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
                    _message.Show($"„{name}“ ist in der Zwischenablage.", InfoSeverity.Success);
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
        return $"{name}: {Value(stats.Current)} (Min. {Value(stats.Minimum)}, Max. {Value(stats.Maximum)}, Ø {Value(stats.Average)})";
    }
}
