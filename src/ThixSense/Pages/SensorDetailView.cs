using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// One sensor: its current value large with minimum, maximum and average, and the tabs Verlauf (the history as a line chart with its axis and
/// time window) | Einstellungen (own name, favourite, "im Infobereich", hidden – Speichern) | Warnungen (the rules that watch it). Buttons:
/// Speichern (on Einstellungen), Warnung anlegen, Zurück. It follows the hub while it is on screen.
/// </summary>
public sealed class SensorDetailView : UserControl
{
    public static string HistoryTab => T("Verlauf", "History");
    public static string SettingsTab => T("Einstellungen", "Settings");
    public static string AlertsTab => T("Warnungen", "Alerts");

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TextBlock _current = new() { FontSize = 44, FontWeight = FontWeight.SemiBold, FontFeatures = Ui.TabularFigures, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _currentCaption = new() { Text = T("Aktuell", "Current") };
    private readonly TextBlock[] _figures = [new(), new(), new()];
    private readonly TextBlock _since = new();
    private readonly LineChart _chart = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TabControl _tabs = new();
    private readonly TextBox _name = FormFields.TextBox();
    private readonly CheckBox _favorite = FormFields.Check(T("Favorit – in der Übersicht, der Kompaktansicht und oben im Menü des Infobereichs",
        "Favorite – in the overview, the compact view and at the top of the notification area menu"));
    private readonly CheckBox _tray = FormFields.Check(T("Im Infobereich – als eigener Wert neben dem Symbol (höchstens vier)",
        "In the notification area – as a value of its own beside the icon (at most four)"));
    private readonly CheckBox _hidden = FormFields.Check(T("Ausblenden – nicht in der Tabelle und nicht in neuen Protokollen", "Hide – not in the table and not in new logs"));
    private readonly MatFacts _facts = new() { LabelWidth = 150 };
    private readonly DataTable _rules;
    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _alertButton = PageLayout.Button("bell", T("Warnung anlegen", "Create alert"));
    private readonly Button _backButton = PageLayout.Back();
    private SensorInfo? _sensor;

    public SensorDetailView()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _currentCaption.Themed("MatText.Muted");
        _since.Themed("MatText.Faint");
        AutomationProperties.SetName(_name, T("Name des Sensors", "Sensor name"));

        var settings = FormFields.Column(
            FormFields.Field("Name", _name, nameof(SensorPreference.CustomName)),
            _favorite,
            FormFields.Field("", _tray, nameof(SensorPreference.ShowInTray)),
            _hidden,
            new Border { Child = _facts, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(20, 8) }.Themed("MatCard"));
        _rules = new DataTable(
        [
            new TableColumn(T("Warnung", "Alert"), new GridLength(1, GridUnitType.Star), row => DataTable.TwoLines(((AlertRule)row).Name, AlertService.Describe((AlertRule)row), "bell")),
            new TableColumn(T("Zustand", "State"), new GridLength(150), row => AlertsPage.StateCell((AlertRule)row)),
        ], T("Warnungen dieses Sensors", "Alerts of this sensor"))
        {
            KeyOf = row => ((AlertRule)row).Id,
            EmptyText = T("Noch keine Warnung für diesen Sensor. „Warnung anlegen“ meldet sich, wenn er eine Grenze über- oder unterschreitet.",
                "No alert for this sensor yet. “Create alert” speaks up when it goes above or below a limit."),
        };
        _rules.RowActivated += (_, row) => (Ui.WindowOf(this) as MainWindow)?.ShowAlert(((AlertRule)row).Id);

        _tabs.ItemsSource = new[]
        {
            PageLayout.Tab(HistoryTab, _chart, scroll: false),
            PageLayout.Tab(SettingsTab, settings),
            PageLayout.Tab(AlertsTab, new Border { Margin = new Thickness(0, 4, 0, 0), Child = _rules }, scroll: false),
        };
        _tabs.SelectionChanged += (_, _) => UpdateButtons();

        _saveButton.Click += (_, _) => Save();
        _alertButton.Click += (_, _) =>
        {
            if (_sensor is not null)
            {
                (Ui.WindowOf(this) as MainWindow)?.ShowNewAlert(_sensor.Key);
            }
        };
        _backButton.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);

        var values = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*"), ColumnSpacing = 36, Margin = new Thickness(0, 18, 0, 2) };
        var current = new StackPanel { Spacing = 0, Children = { _current, _currentCaption } };
        values.Children.Add(current);
        string[] captions = ["Minimum", "Maximum", T("Durchschnitt", "Average")];
        for (var index = 0; index < 3; index++)
        {
            _figures[index].FontSize = 22;
            _figures[index].FontWeight = FontWeight.SemiBold;
            _figures[index].FontFeatures = Ui.TabularFigures;
            _figures[index].Use(TextBlock.ForegroundProperty, "Mat.Text");
            var caption = new TextBlock { Text = captions[index] }.Themed("MatText.Muted");
            var figure = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2), Children = { _figures[index], caption } };
            Grid.SetColumn(figure, index + 1);
            values.Children.Add(figure);
        }

        _since.VerticalAlignment = VerticalAlignment.Bottom;
        _since.HorizontalAlignment = HorizontalAlignment.Right;
        _since.Margin = new Thickness(0, 0, 0, 4);
        Grid.SetColumn(_since, 4);
        values.Children.Add(_since);

        var header = new StackPanel { Children = { PageLayout.Header(_title, _subtitle), values } };
        Content = PageLayout.Form(header, _message, _tabs, new ActionBar { Children = { _saveButton, _alertButton, _backButton } });
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Closed?.Invoke(this, EventArgs.Empty);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble);
        HubFollower.Attach(this, Show);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == Core.Infrastructure.EntityKind.Alert)
            {
                Ui.Post(LoadRules);
            }
        };
    }

    /// <summary>"Zurück" (or Esc): the page shows the table again.</summary>
    public event EventHandler? Closed;

    public SensorInfo? Sensor => _sensor;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public LineChart Chart => _chart;

    public TextBox NameBox => _name;

    public CheckBox FavoriteBox => _favorite;

    public CheckBox TrayBox => _tray;

    public CheckBox HiddenBox => _hidden;

    public DataTable Rules => _rules;

    public Button SaveButton => _saveButton;

    public Button AlertButton => _alertButton;

    public Button BackButton => _backButton;

    public string CurrentText => _current.Text ?? "";

    public string MinimumText => _figures[0].Text ?? "";

    public string MaximumText => _figures[1].Text ?? "";

    public string AverageText => _figures[2].Text ?? "";

    /// <summary>Shows a sensor; <paramref name="tab"/> chooses the tab (else Verlauf).</summary>
    public void Load(SensorInfo sensor, string? tab = null)
    {
        _sensor = sensor;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var catalog = SensorHub.Current.Catalog;
        var hardware = catalog.FindHardware(sensor.HardwareKey);
        var preference = SensorPreferenceService.Of(sensor.Key);
        _title.Text = SensorPreferenceService.DisplayName(sensor);
        _subtitle.Text = string.Join(" · ", new[] { hardware?.Name, SensorFormat.KindName(sensor.Kind), sensor.Role != SensorRole.None ? SensorFormat.RoleName(sensor.Role) : null }
            .Where(part => !string.IsNullOrEmpty(part)));
        _name.Text = preference.CustomName;
        _name.Watermark = sensor.Name;
        _favorite.IsChecked = preference.IsFavorite;
        _tray.IsChecked = preference.ShowInTray;
        _hidden.IsChecked = preference.IsHidden;
        _facts.Facts =
        [
            new MatFact(T("Name der Quelle", "Name in the source"), sensor.Name),
            new MatFact("Hardware", hardware?.Name ?? "–"),
            new MatFact(T("Art", "Type"), $"{SensorFormat.KindName(sensor.Kind)} ({SensorFormat.Unit(sensor.Kind)})"),
            .. sensor.Role != SensorRole.None
                ? [new MatFact(T("Rolle", "Role"), F("{0} – gilt auf jedem Computer", "{0} – applies on every computer", SensorFormat.RoleName(sensor.Role)))]
                : Array.Empty<MatFact>(),
            new MatFact(T("Schlüssel", "Key"), sensor.Key, IsMono: true),
        ];
        SelectTab(tab ?? HistoryTab);
        UpdateButtons();
        LoadRules();
        Show(SensorHub.Current);
    }

    public void SelectTab(string header) =>
        _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().FirstOrDefault(tab => (tab.Header as string ?? "").StartsWith(header, StringComparison.Ordinal))
                             ?? _tabs.Items.OfType<TabItem>().First();

    /// <summary>The name field takes the focus (Umbenennen …).</summary>
    public void FocusName() => Dispatcher.UIThread.Post(() =>
    {
        _name.Focus(NavigationMethod.Tab);
        _name.SelectAll();
    }, DispatcherPriority.Loaded);

    /// <summary>Saves the tab Einstellungen through the business layer; an error shows at its field.</summary>
    public bool Save()
    {
        if (_sensor is null)
        {
            return false;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            var before = SensorPreferenceService.Of(_sensor.Key);
            SensorPreferenceService.Set(_sensor.Key, before with
            {
                CustomName = _name.Text ?? "",
                IsFavorite = _favorite.IsChecked == true,
                ShowInTray = _tray.IsChecked == true,
                IsHidden = _hidden.IsChecked == true,
            });
            _title.Text = SensorPreferenceService.DisplayName(_sensor);
            _message.Show(T("Gespeichert.", "Saved."), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            _message.Hide();
            PageLayout.ShowError(this, _tabs, _message, exception);
            return false;
        }
    }

    private void Show(SensorSnapshot snapshot)
    {
        if (_sensor is not { } sensor)
        {
            return;
        }

        if (snapshot.StatsOf(sensor.Key) is { } stats)
        {
            var reference = Math.Max(Math.Abs(stats.Maximum), Math.Abs(stats.Minimum));
            _current.Text = SensorFormat.ValueScaled(sensor.Kind, stats.Current, reference);
            _figures[0].Text = SensorFormat.ValueScaled(sensor.Kind, stats.Minimum, reference);
            _figures[1].Text = SensorFormat.ValueScaled(sensor.Kind, stats.Maximum, reference);
            _figures[2].Text = SensorFormat.ValueScaled(sensor.Kind, stats.Average, reference);
            _since.Text = F("aus {0}", "from {0}", Texts.Count((int)Math.Min(int.MaxValue, stats.Count), T("Messung", "sample"), T("Messungen", "samples")));
        }
        else
        {
            _current.Text = "–";
            foreach (var figure in _figures)
            {
                figure.Text = "–";
            }

            _since.Text = "";
        }

        var history = SensorHub.History(sensor.Key);
        var scale = ChartScale.For(sensor.Kind, history.Count > 0 ? history.Max(point => Math.Abs(point.Value)) : 0);
        _chart.Unit = scale.Unit;
        _chart.Floor = scale.Floor;
        _chart.Ceiling = scale.Ceiling;
        var end = snapshot.Time == DateTimeOffset.MinValue ? Core.Infrastructure.AppClock.UtcNow : snapshot.Time;
        _chart.Window = (end - SensorHub.HistoryWindow, end);
        _chart.EmptyText = T("Noch kein Verlauf – die Werte kommen mit der nächsten Abfrage.", "No history yet – the values come with the next poll.");
        _chart.Series =
        [
            new ChartSeries(SensorPreferenceService.DisplayName(sensor), Texts.ColorOf(sensor.Kind), history.Select(point => point.Time).ToList(),
                history.Select(point => scale.ToChart(point.Value)).ToList(), scale.Format),
        ];
    }

    private void LoadRules()
    {
        if (_sensor is null)
        {
            return;
        }

        var rules = AlertService.RulesFor(_sensor, SensorHub.Current.Catalog);
        _rules.Items = rules.Cast<object>().ToList();
        ((TabItem)_tabs.Items[2]!).Header = rules.Count > 0 ? $"{AlertsTab} ({rules.Count})" : AlertsTab;
    }

    private void UpdateButtons() => _saveButton.IsVisible = (_tabs.SelectedItem as TabItem)?.Header as string == SettingsTab;
}
