using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// "Warnungen": the rules that notify (synced with every computer of the account) – the toolbar above the table (search, filter, order), a dot
/// with the state of each (Ausgelöst while its value is still beyond the threshold, Aktiv, Aus, or the rule of another computer), the actions
/// below (Neue Warnung, Bearbeiten, Ein-/Ausschalten) and the create/update page of one rule (<see cref="AlertForm"/>).
/// </summary>
public sealed class AlertsPage : UserControl, ISensePage
{
    private static string[] Filters =>
        [T("Alle Warnungen", "All alerts"), T("Eingeschaltet", "Turned on"), T("Ausgeschaltet", "Turned off"), T("Gerade ausgelöst", "Triggered now"), T("Für diesen Computer", "For this computer")];

    private static string[] Sorts => [T("Nach Name", "By name"), T("Zuletzt geändert", "Last changed"), T("Nach Sensor", "By sensor")];

    private readonly ListToolbar _toolbar = new(T("Warnungen durchsuchen", "Search alerts"), Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("plus", T("Neue Warnung", "New alert"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _toggleButton = PageLayout.Button("toggle", T("Ausschalten", "Turn off"));
    private readonly Control _listView;
    private readonly AlertForm _form = new();
    private IReadOnlyList<AlertRule> _rules = [];
    private HashSet<Guid> _active = [];

    public AlertsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Zustand", "State"), new GridLength(150), row => StateCell((AlertRule)row)),
            new TableColumn(T("Warnung", "Alert"), new GridLength(3, GridUnitType.Star), row => DataTable.TwoLines(((AlertRule)row).Name, AlertService.Describe((AlertRule)row))),
            new TableColumn(T("Gilt für", "Applies to"), new GridLength(1.4, GridUnitType.Star), row => DataTable.Text(Scope((AlertRule)row), muted: true)),
            new TableColumn(T("Dann", "Then"), new GridLength(1.3, GridUnitType.Star), row => Then((AlertRule)row)),
        ], T("Warnungen", "Alerts"))
        {
            KeyOf = row => ((AlertRule)row).Id,
            EmptyText = T("Noch keine Warnungen. „Neue Warnung“ meldet sich, wenn ein Sensor eine Grenze über- oder unterschreitet – zum Beispiel die CPU über 90 °C.",
                "No alerts yet. A “New alert” speaks up when a sensor goes above or below a limit – for example the CPU above 90 °C."),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowForm((AlertRule)row);
        _form.Closed += (_, result) =>
        {
            ShowList();
            if (result is null)
            {
                _message.Hide();
                return;
            }

            _message.Show(result.Message, InfoSeverity.Success);
            if (result.Select is { } id && _rules.FirstOrDefault(rule => rule.Id == id) is { } rule)
            {
                _table.SelectedItem = rule;
            }
        };

        _newButton.Click += (_, _) => ShowNew(null);
        _editButton.Click += (_, _) =>
        {
            if (Selected() is { } rule)
            {
                ShowForm(rule);
            }
        };
        _toggleButton.Click += (_, _) => ToggleSelected();
        _toolbar.Changed += (_, _) => Show();
        _listView = PageLayout.List(T("Warnungen", "Alerts"),
            T("Eine Warnung meldet sich, wenn ein Sensor eine Grenze eine Weile über- oder unterschreitet – auf Wunsch startet sie ein Protokoll. Mit MatCloud gilt sie auf allen deinen Computern.",
                "An alert speaks up when a sensor stays above or below a limit for a while – if you like, it starts a log. With MatCloud it applies on all your computers."),
            _toolbar, _message, _table, new ActionBar { Children = { _newButton, _editButton, _toggleButton } }, _count);
        Content = _listView;
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind is EntityKind.Alert or EntityKind.Computer)
            {
                Ui.Post(Load);
            }
        };

        // the dots follow the rules that are fired now (they change with the ticks)
        HubFollower.Attach(_listView, _ =>
        {
            var active = AlertService.ActiveRules().ToHashSet();
            if (!active.SetEquals(_active))
            {
                _active = active;
                Show();
            }
        });
        Load();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    public AlertForm Form => _form;

    public Button NewButton => _newButton;

    public Button EditButton => _editButton;

    public Button ToggleButton => _toggleButton;

    public IReadOnlyList<AlertRule> Rules => _rules;

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    /// <summary>The form of a new rule, for a sensor of this computer when given ("Warnung anlegen" of a sensor).</summary>
    public void ShowNew(string? sensorKey)
    {
        Content = _form;
        _form.LoadNew(sensorKey);
    }

    /// <summary>The form of a rule (a rule of a sensor's tab, the notification).</summary>
    public void ShowEdit(Guid id)
    {
        if (AlertService.Get(id) is { } rule)
        {
            ShowForm(rule);
        }
    }

    /// <summary>The state of a rule as a dot with its word: Ausgelöst, Aktiv, Aus, or the rule of another computer.</summary>
    internal static Control StateCell(AlertRule rule)
    {
        var (word, color) = !AlertService.AppliesHere(rule) ? (T("Anderer Computer", "Other computer"), "Mat.TextFaint")
            : !rule.IsEnabled ? (T("Aus", "Off"), "Mat.TextFaint")
            : AlertService.ActiveRules().Contains(rule.Id) ? (T("Ausgelöst", "Triggered"), "Mat.Danger")
            : (T("Aktiv", "Active"), "Mat.Success");
        var dot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center }.Use(Shape.FillProperty, color);
        var text = new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (color == "Mat.Danger")
        {
            text.FontWeight = FontWeight.SemiBold;
            text.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        }

        var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, text } };
        AutomationProperties.SetName(cell, word);
        return cell;
    }

    /// <summary>"Alle Computer", "ANNA-PC (dieser)", "ANNAS-MACBOOK".</summary>
    internal static string Scope(AlertRule rule) => rule.ComputerId switch
    {
        null => T("Alle Computer", "All computers"),
        { } id when id == ComputerService.ThisComputerId => F("{0} (dieser)", "{0} (this one)", AppInfo.MachineName),
        { } id => ComputerService.Get(id)?.Name ?? T("Ein anderer Computer", "Another computer"),
    };

    /// <summary>"jeden Computer", "diesen Computer (ANNA-PC)", "ANNAS-MACBOOK" – the scope in a sentence ("Gilt für …").</summary>
    internal static string ScopeSentence(AlertRule rule) => rule.ComputerId switch
    {
        null => T("jeden Computer", "every computer"),
        { } id when id == ComputerService.ThisComputerId => F("diesen Computer ({0})", "this computer ({0})", AppInfo.MachineName),
        { } id => ComputerService.Get(id)?.Name ?? T("einen anderen Computer", "another computer"),
    };

    /// <summary>"Mitteilung + Protokoll", "Nur Protokoll", "Nichts" (the pause stays in the form and the tooltip).</summary>
    private static Control Then(AlertRule rule)
    {
        var text = (rule.Notify, rule.StartLog) switch
        {
            (true, true) => T("Mitteilung + Protokoll", "Notification + log"),
            (true, false) => T("Mitteilung", "Notification"),
            (false, true) => T("Protokoll", "Log"),
            _ => T("Nur anzeigen", "Show only"),
        };
        var cell = DataTable.Text(text, muted: true);
        ToolTip.SetTip(cell, rule.CooldownMinutes > 0 ? F("Danach {0} Min. Pause", "Then {0} min cooldown", rule.CooldownMinutes) : T("Ohne Pause", "No cooldown"));
        return cell;
    }

    private void Load()
    {
        _rules = AlertService.List();
        _active = AlertService.ActiveRules().ToHashSet();
        Show();
    }

    private void Show()
    {
        IEnumerable<AlertRule> shown = _rules.Where(rule => _toolbar.Matches(rule.Name, rule.SensorName, AlertService.Describe(rule), Scope(rule)));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(rule => rule.IsEnabled),
            2 => shown.Where(rule => !rule.IsEnabled),
            3 => shown.Where(rule => _active.Contains(rule.Id)),
            4 => shown.Where(AlertService.AppliesHere),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderByDescending(rule => rule.UpdateDate),
            2 => shown.OrderBy(rule => rule.SensorName.Length > 0 ? rule.SensorName : SensorFormat.RoleName(rule.Role), StringComparer.CurrentCultureIgnoreCase),
            _ => shown.OrderBy(rule => rule.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        var total = Texts.Count(_rules.Count, T("Warnung", "alert"), T("Warnungen", "alerts"));
        _count.Text = list.Count == _rules.Count ? total : F("{0} von {1}", "{0} of {1}", list.Count, total);
        UpdateActions();
    }

    private void ShowForm(AlertRule rule)
    {
        Content = _form;
        _form.Load(rule);
    }

    private AlertRule? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as AlertRule : null;

    private void UpdateActions()
    {
        var rule = Selected();
        _editButton.IsEnabled = rule is not null;
        _toggleButton.IsEnabled = rule is not null;
        ((IconLabel)_toggleButton.Content!).Text = rule is { IsEnabled: false } ? T("Einschalten", "Turn on") : T("Ausschalten", "Turn off");
    }

    private void ToggleSelected()
    {
        if (Selected() is not { } rule)
        {
            return;
        }

        try
        {
            AlertService.Update(rule.Id, AlertService.ToInput(rule) with { IsEnabled = !rule.IsEnabled });
            _message.Show(rule.IsEnabled
                ? F("„{0}“ ist ausgeschaltet.", "“{0}” is turned off.", rule.Name)
                : F("„{0}“ ist eingeschaltet.", "“{0}” is turned on.", rule.Name), InfoSeverity.Success);
            Load();
            _table.SelectedItem = _rules.FirstOrDefault(other => other.Id == rule.Id);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

/// <summary>What a form tells its list when it closes: the message, and which row to select.</summary>
public sealed record FormResult(string Message, Guid? Select);
