using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;
using ThixSense.Dialogs;

namespace ThixSense.Pages;

/// <summary>
/// The create/update page of an alert: name; the sensor – by its role on every computer ("CPU-Temperatur auf jedem Computer") or a sensor of
/// this computer –; über / unter a threshold in the unit shown (°F when set; MB/s for data rates), how long, the pause between two
/// notifications; Benachrichtigen, Protokoll starten, Aktiv. Speichern, Zurück, gap, Löschen. AlertService checks everything; an error shows at
/// its field.
/// </summary>
public sealed class AlertForm : UserControl
{
    private static readonly SensorRole[] Roles = Enum.GetValues<SensorRole>().Where(role => role != SensorRole.None).ToArray();

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TextBox _name = FormFields.TextBox("z. B. CPU zu heiß");
    private readonly RadioButton _byRole = new() { Content = "Nach Art – auf jedem Computer", GroupName = "AlertSensor" };
    private readonly RadioButton _bySensor = new() { Content = "Ein Sensor dieses Computers", GroupName = "AlertSensor" };
    private readonly ComboBox _role = new() { MinWidth = 340, ItemsSource = Roles.Select(SensorFormat.RoleName).ToList() };
    private readonly ComboBox _sensor = new() { MinWidth = 340, MaxWidth = 520, MaxDropDownHeight = 420 };
    private readonly ComboBox _comparison = new() { Width = 120, ItemsSource = new[] { "über", "unter" } };
    private readonly TextBox _threshold = new() { Width = 120, HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _unit = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly MatFormField _thresholdField;
    private readonly TextBox _duration = new() { Width = 120, HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly TextBox _cooldown = new() { Width = 120, HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly CheckBox _notify = FormFields.Check("Benachrichtigen – eine Mitteilung, auch bei geschlossenem Fenster");
    private readonly CheckBox _startLog = FormFields.Check("Protokoll starten – wenn gerade keines läuft");
    private readonly CheckBox _enabled = FormFields.Check("Aktiv");
    private readonly Button _saveButton = PageLayout.Primary("save", "Speichern");
    private readonly Button _deleteButton = PageLayout.Delete();
    private List<SensorInfo> _sensors = [];
    private AlertRule? _rule;
    private Guid? _computerId;
    private bool _loading;

    public AlertForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_name, "Name der Warnung");
        AutomationProperties.SetName(_role, "Art des Sensors");
        AutomationProperties.SetName(_sensor, "Sensor");
        AutomationProperties.SetName(_comparison, "Vergleich");
        AutomationProperties.SetName(_threshold, "Schwellwert");
        AutomationProperties.SetName(_duration, "Dauer in Sekunden");
        AutomationProperties.SetName(_cooldown, "Pause in Minuten");
        _threshold.FontFeatures = Ui.TabularFigures;
        _byRole.IsCheckedChanged += (_, _) => UpdateSensorChoice();
        _bySensor.IsCheckedChanged += (_, _) => UpdateSensorChoice();
        _role.SelectionChanged += (_, _) => UpdateUnit();
        _sensor.SelectionChanged += (_, _) => UpdateUnit();

        var sensorChoice = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _byRole,
                Indented(_role),
                _bySensor,
                Indented(_sensor),
            },
        };
        var condition = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _comparison, _threshold, _unit } };
        _thresholdField = FormFields.Field("Wenn der Wert", condition, nameof(AlertInput.Threshold));
        var column = FormFields.Column(
            FormFields.Field("Name", _name, nameof(AlertInput.Name)),
            FormFields.Field("Sensor", sensorChoice, nameof(AlertInput.SensorKey)),
            _thresholdField,
            FormFields.Field("Mindestens so lange", WithUnit(_duration, "Sekunden"), nameof(AlertInput.DurationSeconds),
                "0 meldet sofort; sonst erst, wenn der Wert so lange jenseits der Grenze bleibt."),
            FormFields.Field("Pause danach", WithUnit(_cooldown, "Minuten"), nameof(AlertInput.CooldownMinutes),
                "So lange meldet sich dieselbe Warnung nicht noch einmal."),
            _notify,
            _startLog,
            _enabled);
        column.Margin = new Thickness(0, 4, 0, 0);

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) =>
        {
            if (Save() is { } rule)
            {
                Closed?.Invoke(this, new FormResult($"Die Warnung „{rule.Name}“ ist gespeichert.", rule.Id));
            }
        };
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        var body = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, body, new ActionBar { Children = { _saveButton, back, _deleteButton } });
    }

    /// <summary>The form was left: what to tell on the list, or null ("Zurück").</summary>
    public event EventHandler<FormResult?>? Closed;

    public TextBox NameBox => _name;

    public RadioButton ByRole => _byRole;

    public RadioButton BySensor => _bySensor;

    public ComboBox RoleBox => _role;

    public ComboBox SensorBox => _sensor;

    public ComboBox ComparisonBox => _comparison;

    public TextBox ThresholdBox => _threshold;

    public string UnitText => _unit.Text ?? "";

    public TextBox DurationBox => _duration;

    public TextBox CooldownBox => _cooldown;

    public CheckBox NotifyBox => _notify;

    public CheckBox StartLogBox => _startLog;

    public CheckBox EnabledBox => _enabled;

    public Button SaveButton => _saveButton;

    public Button DeleteButton => _deleteButton;

    public InfoBar Message => _message;

    public AlertRule? Rule => _rule;

    /// <summary>A new rule; for a sensor of this computer when given (its name and a sensible threshold suggested).</summary>
    public void LoadNew(string? sensorKey)
    {
        var catalog = SensorHub.Current.Catalog;
        var sensor = sensorKey is null ? null : catalog.Find(sensorKey);
        var input = new AlertInput { Role = SensorRole.CpuTemperature, Threshold = 90 };
        if (sensor is not null)
        {
            var name = SensorPreferenceService.DisplayName(sensor);
            input = input with
            {
                Name = $"{name} zu hoch",
                SensorKey = sensor.Key,
                Role = sensor.Role,
                SensorName = name,
                Kind = sensor.Kind,
                ComputerId = ComputerService.ThisComputerId,
                Threshold = Suggest(sensor, SensorHub.Current),
            };
        }

        _rule = null;
        _computerId = input.ComputerId;
        _title.Text = "Neue Warnung";
        _subtitle.Text = sensor is null ? "Sie gilt sofort auf diesem Computer – mit MatCloud auch auf deinen anderen." : $"Für {Texts.SensorPath(sensor, catalog)}";
        _deleteButton.IsVisible = false;
        Fill(input, bySensor: sensor is not null);
    }

    /// <summary>An existing rule.</summary>
    public void Load(AlertRule rule)
    {
        _rule = rule;
        _computerId = rule.ComputerId;
        _title.Text = rule.Name;
        _subtitle.Text = SettingsService.Get().Cloud.IsConnected
            ? $"Gilt für {AlertsPage.ScopeSentence(rule)} · {Texts.CloudState(rule.SyncState)}"
            : $"Gilt für {AlertsPage.ScopeSentence(rule)}";
        _deleteButton.IsVisible = true;
        Fill(AlertService.ToInput(rule), bySensor: rule.SensorKey.Length > 0);
    }

    /// <summary>Saves the form through the business layer; null when something is wrong (shown at its field).</summary>
    public AlertRule? Save()
    {
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        if (!Ui.TryParseNumber(_threshold.Text, out var shown))
        {
            return Error(nameof(AlertInput.Threshold), "Bitte eine Zahl angeben, z. B. 85, 1,2 oder 4.500.");
        }

        if (!Ui.TryParseWholeNumber(_duration.Text, out var duration))
        {
            return Error(nameof(AlertInput.DurationSeconds), "Bitte eine ganze Zahl von Sekunden angeben.");
        }

        if (!Ui.TryParseWholeNumber(_cooldown.Text, out var cooldown))
        {
            return Error(nameof(AlertInput.CooldownMinutes), "Bitte eine ganze Zahl von Minuten angeben.");
        }

        var input = new AlertInput
        {
            Name = _name.Text ?? "",
            Comparison = _comparison.SelectedIndex == 1 ? AlertComparison.Below : AlertComparison.Above,
            DurationSeconds = duration,
            CooldownMinutes = cooldown,
            Notify = _notify.IsChecked == true,
            StartLog = _startLog.IsChecked == true && _startLog.IsVisible,
            IsEnabled = _enabled.IsChecked == true,
        };
        if (_bySensor.IsChecked == true)
        {
            var sensor = _sensor.SelectedIndex >= 0 && _sensor.SelectedIndex < _sensors.Count ? _sensors[_sensor.SelectedIndex] : null;
            var original = _rule is { SensorKey.Length: > 0 } rule && sensor is null ? rule : null;
            input = input with
            {
                SensorKey = sensor?.Key ?? original?.SensorKey ?? "",
                Role = sensor?.Role ?? original?.Role ?? SensorRole.None,
                SensorName = sensor is null ? original?.SensorName ?? "" : SensorPreferenceService.DisplayName(sensor),
                Kind = sensor?.Kind ?? original?.Kind ?? SensorKind.Temperature,
                ComputerId = sensor is null ? _computerId : ComputerService.ThisComputerId,
            };
        }
        else
        {
            var role = Roles[Math.Max(0, _role.SelectedIndex)];
            input = input with
            {
                Role = role,
                SensorName = SensorFormat.RoleName(role),
                Kind = SensorFormat.KindOf(role),
                ComputerId = _rule?.SensorKey.Length == 0 ? _computerId : null,
            };
        }

        var (_, factor) = ThresholdUnit(input.Kind);
        input = input with { Threshold = SensorFormat.ToBase(input.Kind, shown * factor) };
        try
        {
            var saved = _rule is null ? AlertService.Create(input) : AlertService.Update(_rule.Id, input);
            _rule = saved;
            return saved;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, null, _message, exception);
            return null;
        }
    }

    /// <summary>The unit a threshold of a kind is typed in, and its factor to the base unit (data rates in MB/s).</summary>
    internal static (string Unit, double Factor) ThresholdUnit(SensorKind kind) =>
        kind == SensorKind.Throughput ? ("MB/s", 1024 * 1024) : (SensorFormat.Unit(kind), 1);

    private void Fill(AlertInput input, bool bySensor)
    {
        _loading = true;
        try
        {
            _message.Hide();
            FormErrors.ShowError(this, null, "");
            var catalog = SensorHub.Current.Catalog;
            _sensors = catalog.Sensors.Where(sensor => !SensorPreferenceService.Of(sensor.Key).IsHidden || sensor.Key == input.SensorKey).ToList();
            _sensor.ItemsSource = _sensors.Select(sensor => Texts.SensorPath(sensor, catalog)).ToList();
            _sensor.SelectedIndex = _sensors.FindIndex(sensor => sensor.Key == input.SensorKey);
            _sensor.PlaceholderText = input.SensorKey.Length > 0 && _sensor.SelectedIndex < 0 ? $"{input.SensorName} (nicht auf diesem Computer)" : "Sensor wählen";
            _role.SelectedIndex = Math.Max(0, Array.IndexOf(Roles, input.Role == SensorRole.None ? SensorRole.CpuTemperature : input.Role));
            _byRole.IsChecked = !bySensor;
            _bySensor.IsChecked = bySensor;
            _name.Text = input.Name;
            _comparison.SelectedIndex = input.Comparison == AlertComparison.Below ? 1 : 0;
            var kind = bySensor ? input.Kind : SensorFormat.KindOf(input.Role == SensorRole.None ? SensorRole.CpuTemperature : input.Role);
            var (_, factor) = ThresholdUnit(kind);
            _threshold.Text = (SensorFormat.FromBase(kind, input.Threshold) / factor).ToString("0.##", SensorFormat.Culture);
            _duration.Text = input.DurationSeconds.ToString(SensorFormat.Culture);
            _cooldown.Text = input.CooldownMinutes.ToString(SensorFormat.Culture);
            _notify.IsChecked = input.Notify;
            _startLog.IsChecked = input.StartLog;
            _enabled.IsChecked = input.IsEnabled;
        }
        finally
        {
            _loading = false;
        }

        UpdateSensorChoice();
    }

    private void UpdateSensorChoice()
    {
        _role.IsVisible = _byRole.IsChecked == true;
        _sensor.IsVisible = _bySensor.IsChecked == true;
        UpdateStartLog();
        UpdateUnit();
    }

    /// <summary>
    /// "Protokoll starten" where it can take effect (hide what does not apply): a policy that forbids logs on this computer hides it for a rule of
    /// this computer; a rule for every computer may still start one on the others, which the tooltip says.
    /// </summary>
    private void UpdateStartLog()
    {
        if (!AccessPolicy.IsLoggingDisabled)
        {
            _startLog.IsVisible = true;
            ToolTip.SetTip(_startLog, null);
            return;
        }

        var onlyHere = _bySensor.IsChecked == true || (_rule is { SensorKey.Length: 0 } && _computerId == ComputerService.ThisComputerId);
        _startLog.IsVisible = !onlyHere;
        ToolTip.SetTip(_startLog, "Auf diesem Computer verbietet eine Richtlinie Protokolle – die Warnung startet eines nur auf deinen anderen Computern.");
    }

    /// <summary>The unit beside the threshold, and the current value of the chosen sensor as the hint.</summary>
    private void UpdateUnit()
    {
        var snapshot = SensorHub.Current;
        SensorInfo? sensor;
        SensorKind kind;
        if (_bySensor.IsChecked == true)
        {
            sensor = _sensor.SelectedIndex >= 0 && _sensor.SelectedIndex < _sensors.Count ? _sensors[_sensor.SelectedIndex] : null;
            kind = sensor?.Kind ?? _rule?.Kind ?? SensorKind.Temperature;
        }
        else
        {
            var role = Roles[Math.Max(0, _role.SelectedIndex)];
            sensor = snapshot.Catalog.FindRole(role);
            kind = SensorFormat.KindOf(role);
        }

        var (unit, _) = ThresholdUnit(kind);
        var previous = _unit.Text;
        _unit.Text = unit;
        _thresholdField.Hint = sensor is not null && snapshot.ValueOf(sensor.Key) is { } value
            ? $"Gerade auf diesem Computer: {SensorFormat.Value(sensor, value)}"
            : _byRole.IsChecked == true ? "Dieser Computer hat keinen solchen Sensor – die Warnung gilt auf deinen anderen." : null;
        if (!_loading && previous is { Length: > 0 } && previous != unit && sensor is not null && _rule is null)
        {
            _threshold.Text = (SensorFormat.FromBase(kind, Suggest(sensor, snapshot)) / ThresholdUnit(kind).Factor).ToString("0.##", SensorFormat.Culture);
        }
    }

    /// <summary>A sensible threshold for a sensor: 90 °C, 95 %, else a quarter above what it reached so far.</summary>
    private static double Suggest(SensorInfo sensor, SensorSnapshot snapshot) => sensor.Kind switch
    {
        SensorKind.Temperature => 90,
        SensorKind.Load or SensorKind.Control or SensorKind.Level or SensorKind.Humidity => 95,
        _ when snapshot.StatsOf(sensor.Key) is { } stats => Math.Round(Math.Max(Math.Abs(stats.Maximum), stats.HasCurrent ? Math.Abs(stats.Current) : 0) * 1.25, 2),
        _ => 0,
    };

    private AlertRule? Error(string field, string message)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            _message.Show(message, InfoSeverity.Error);
        }

        return null;
    }

    private async Task DeleteAsync()
    {
        if (_rule is not { } rule)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Warnung löschen?",
                $"Die Warnung „{rule.Name}“ wird gelöscht – mit MatCloud auf allen deinen Computern.", "Löschen", isDestructive: true))
        {
            return;
        }

        try
        {
            AlertService.Delete(rule.Id);
            Closed?.Invoke(this, new FormResult($"Die Warnung „{rule.Name}“ ist gelöscht.", null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private static Control Indented(Control control)
    {
        control.Margin = new Thickness(28, 0, 0, 4);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        return control;
    }

    private static Control WithUnit(TextBox box, string unit)
    {
        box.FontFeatures = Ui.TabularFigures;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { box, new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted") },
        };
    }
}
