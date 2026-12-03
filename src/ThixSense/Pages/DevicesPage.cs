using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Dialogs;

namespace ThixSense.Pages;

/// <summary>
/// "Geräte": every computer of the account through ThixCloud – this one first, with its values now; the others as they wrote their status last
/// (when, their main values, their model). Toolbar above (search, filter by system, order), "Jetzt teilen" and "Öffnen" below; the detail shows
/// the summary in the same tabs as the page System, with "Entfernen". Without a connection the page says what it would show and leads to the
/// sign-in.
/// </summary>
public sealed class DevicesPage : UserControl, ISensePage
{
    private static readonly string[] Filters = ["Alle Computer", "Windows", "macOS"];
    private static readonly string[] Sorts = ["Nach Name", "Zuletzt gesehen"];

    private readonly ListToolbar _toolbar = new("Computer durchsuchen", Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _shareButton = PageLayout.Primary("upload", "Jetzt teilen");
    private readonly Button _openButton = PageLayout.Button("arrow-right", "Öffnen");
    private readonly Control _listView;
    private readonly Control _connectView;
    private readonly DeviceDetail _detail = new();
    private IReadOnlyList<ComputerEntry> _computers = [];

    public DevicesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn("Computer", new GridLength(2.8, GridUnitType.Star), row => NameCell((ComputerEntry)row)),
            new TableColumn("Zuletzt", new GridLength(110), row => DataTable.Text(LastSeen((ComputerEntry)row), muted: true)),
            new TableColumn("Prozessor", new GridLength(1, GridUnitType.Star), row => Values((ComputerEntry)row, SensorRole.CpuTemperature, SensorRole.CpuLoad)),
            new TableColumn("Grafik", new GridLength(1, GridUnitType.Star), row => Values((ComputerEntry)row, SensorRole.GpuTemperature, SensorRole.GpuLoad)),
            new TableColumn("Speicher", new GridLength(0.8, GridUnitType.Star), row => Values((ComputerEntry)row, SensorRole.MemoryLoad, SensorRole.MemoryUsed)),
            new TableColumn("Akku", new GridLength(0.7, GridUnitType.Star), row => Values((ComputerEntry)row, SensorRole.BatteryCharge, SensorRole.BatteryPower)),
        ], "Computer")
        {
            KeyOf = row => ((ComputerEntry)row).Id,
            EmptyText = "Kein Computer passt zur Suche.",
        };
        _table.SelectionChanged += (_, _) => _openButton.IsEnabled = _table.SelectedItems.Count == 1;
        _table.RowActivated += (_, row) => ShowDetail((ComputerEntry)row);
        _detail.Closed += (_, result) =>
        {
            ShowList();
            if (result is not null)
            {
                _message.Show(result.Message, InfoSeverity.Success);
            }
        };
        _shareButton.Click += (_, _) => ShareNow();
        _openButton.Click += (_, _) =>
        {
            if (_table.SelectedItem is ComputerEntry entry)
            {
                ShowDetail(entry);
            }
        };
        _toolbar.Changed += (_, _) => Show();
        _listView = PageLayout.List("Geräte",
            "Jeder Computer deines Kontos mit seinen wichtigsten Werten – so, wie er sie zuletzt geteilt hat. Ein Doppelklick zeigt, woraus er besteht.",
            _toolbar, _message, _table, new ActionBar { Children = { _shareButton, _openButton } }, _count);

        var connect = PageLayout.Primary("cloud", "Mit ThixCloud verbinden");
        connect.Click += (_, _) => (Ui.WindowOf(this) as MainWindow)?.ShowSettings(SettingsPage.CloudTab);
        ConnectButton = connect;
        var empty = PageLayout.EmptyState("monitor", "Alle deine Computer an einem Ort",
            "Mit ThixCloud siehst du hier jeden PC und Mac deines Kontos – wann er zuletzt da war, seine Temperaturen und Auslastung und woraus er besteht.",
            connect);
        empty.Margin = new Thickness(0, 8, 0, 0);
        _connectView = PageLayout.Page("Geräte", "Die Computer deines Kontos.", new InfoBar(), empty);

        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Computer)
            {
                Ui.Post(Refresh);
            }
        };
        SyncService.StatusChanged += (_, _) => Ui.Post(Refresh);
        SystemInfoService.Changed += (_, _) => Ui.Post(Refresh);
        Refresh();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    public DeviceDetail Detail => _detail;

    public Button ShareButton => _shareButton;

    public Button OpenButton => _openButton;

    public Button ConnectButton { get; }

    /// <summary>Whether the page shows the hint to connect (not connected).</summary>
    public bool IsConnectShown => Content == _connectView;

    public IReadOnlyList<ComputerEntry> Computers => _computers;

    public void Refresh()
    {
        if (!SettingsService.Get().Cloud.IsConnected)
        {
            Content = _connectView;
            return;
        }

        if (Content != _detail)
        {
            ShowList();
        }
    }

    public void ShowList()
    {
        if (!SettingsService.Get().Cloud.IsConnected)
        {
            Content = _connectView;
            return;
        }

        Content = _listView;
        Load();
    }

    /// <summary>The detail of a computer (tests, snapshots).</summary>
    public void ShowDetail(ComputerEntry entry)
    {
        Content = _detail;
        _detail.Load(entry);
    }

    /// <summary>
    /// The computers: this one first with its values now, then the others as they shared their status. This one only once its summary is read
    /// (never waiting for it on the UI thread: <see cref="SystemInfoService.Changed"/> loads the list again).
    /// </summary>
    private void Load()
    {
        var thisId = ComputerService.ThisComputerId;
        var others = ComputerService.List().Where(entry => entry.Id != thisId);
        _computers = SystemInfoService.TryGet() is null ? [.. others] : [ComputerService.BuildThisComputer(), .. others];
        Show();
    }

    private void Show()
    {
        IEnumerable<ComputerEntry> shown = _computers.Where(entry => _toolbar.Matches(entry.Name, entry.Model, entry.Os, entry.Cpu, entry.Gpu));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(entry => entry.Os.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)),
            2 => shown.Where(entry => entry.Os.StartsWith("macOS", StringComparison.OrdinalIgnoreCase)),
            _ => shown,
        };
        var thisId = ComputerService.ThisComputerId;
        shown = _toolbar.SortIndex == 1
            ? shown.OrderByDescending(entry => entry.Id == thisId).ThenByDescending(entry => entry.LastSeen)
            : shown.OrderByDescending(entry => entry.Id == thisId).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase);
        var list = shown.ToList();

        // hide what does not apply: the battery when no computer has one, the graphics when none tells its values
        _table.SetColumnVisible(3, _computers.Any(entry => entry.Values.ContainsKey(SensorRole.GpuTemperature) || entry.Values.ContainsKey(SensorRole.GpuLoad)));
        _table.SetColumnVisible(5, _computers.Any(entry => entry.Values.ContainsKey(SensorRole.BatteryCharge)));
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _computers.Count ? Texts.Count(_computers.Count, "Computer", "Computer") : $"{list.Count} von {_computers.Count} Computern";
        _openButton.IsEnabled = _table.SelectedItems.Count == 1;
    }

    private void ShareNow()
    {
        try
        {
            if (ComputerService.ShareNow())
            {
                _message.Show("Der Status dieses Computers ist geteilt – deine anderen Computer sehen ihn mit dem nächsten Abgleich.", InfoSeverity.Success);
            }
            else
            {
                _message.Show("Dieser Computer teilt seinen Status nicht (Einstellungen › Cloud › Status teilen, oder eine Richtlinie).", InfoSeverity.Warning,
                    "Einstellungen", () => (Ui.WindowOf(this) as MainWindow)?.ShowSettings(SettingsPage.CloudTab), "settings");
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }

    internal static bool IsThisComputer(ComputerEntry entry) => entry.Id == ComputerService.ThisComputerId;

    /// <summary>"jetzt" for this computer, else "vor 7 Min." / "Gestern, 17:56".</summary>
    internal static string LastSeen(ComputerEntry entry) => IsThisComputer(entry) ? "jetzt" : Texts.Ago(entry.LastSeen);

    private static Control NameCell(ComputerEntry entry)
    {
        var detail = string.Join(" · ", new[] { entry.Os, entry.Model }.Where(part => !string.IsNullOrWhiteSpace(part)));
        const string icon = "monitor";
        var cell = DataTable.TwoLines(entry.Name, detail, icon);
        if (IsThisComputer(entry) && cell.Children[0] is Grid top)
        {
            top.ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*");
            var badge = DataTable.Badge("Dieser Computer");
            badge.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(badge, 2);
            top.Children.Add(badge);
        }

        return cell;
    }

    /// <summary>Two role values of a computer, one above the other ("54 °C" / "12 %"); "–" when it has neither.</summary>
    private static Control Values(ComputerEntry entry, SensorRole first, SensorRole second)
    {
        string? Text(SensorRole role) => entry.Values.TryGetValue(role, out var value) ? SensorFormat.Value(value.Kind, value.Value) : null;
        var top = Text(first);
        var bottom = Text(second);
        if (top is null && bottom is null)
        {
            return DataTable.Text("–", muted: true);
        }

        var main = new TextBlock { Text = top ?? bottom, FontWeight = FontWeight.SemiBold, FontFeatures = Ui.TabularFigures, TextTrimming = TextTrimming.CharacterEllipsis };
        var panel = new StackPanel { Spacing = 2, Children = { main } };
        if (top is not null && bottom is not null)
        {
            var under = new TextBlock { Text = bottom, FontSize = MatTokens.Type.FsXs, FontFeatures = Ui.TabularFigures, TextTrimming = TextTrimming.CharacterEllipsis }
                .Themed("MatText.Muted");
            under.TextWrapping = TextWrapping.NoWrap;
            panel.Children.Add(under);
        }

        ToolTip.SetTip(panel, string.Join(" · ", new[] { (first, top), (second, bottom) }.Where(item => item.Item2 is not null)
            .Select(item => $"{SensorFormat.RoleName(item.Item1)} {item.Item2}")));
        return panel;
    }
}

/// <summary>
/// One computer of the account: its main values as tiles, what it is made of in the tabs of the page System (the same <see cref="SummaryView"/>),
/// Zurück and – with a gap – "Entfernen" (its entry goes from the account; it comes back when that computer shares again). This computer cannot be
/// removed here.
/// </summary>
public sealed class DeviceDetail : UserControl
{
    /// <summary>The tiles of a computer: its hardware groups with two values each (the same groups as the overview).</summary>
    private static readonly (string Icon, string Label, (SensorRole Role, string Caption)[] Figures)[] TileSpecs =
    [
        ("activity", "Prozessor", [(SensorRole.CpuTemperature, "Temperatur"), (SensorRole.CpuLoad, "Auslastung")]),
        ("monitor", "Grafik", [(SensorRole.GpuTemperature, "Temperatur"), (SensorRole.GpuLoad, "Auslastung")]),
        ("layers", "Arbeitsspeicher", [(SensorRole.MemoryLoad, "Belegt"), (SensorRole.MemoryUsed, "In Gebrauch")]),
        ("power", "Akku", [(SensorRole.BatteryCharge, "Ladung"), (SensorRole.BatteryPower, "Leistung")]),
        ("hard-drive", "Laufwerk", [(SensorRole.DriveTemperature, "Temperatur"), (SensorRole.DriveActivity, "Aktivität")]),
    ];

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TilePanel _tiles = new() { MinTileWidth = 190, Spacing = 12, Margin = new Thickness(0, 16, 0, 4) };
    private readonly SummaryView _summary = new();
    private readonly Button _removeButton = PageLayout.Delete("Entfernen");
    private ComputerEntry? _entry;

    public DeviceDetail()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _removeButton.Click += async (_, _) => await RemoveAsync();
        var header = new StackPanel { Children = { PageLayout.Header(_title, _subtitle), _tiles } };
        Content = PageLayout.Form(header, _message, _summary, new ActionBar { Children = { back, _removeButton } });
    }

    /// <summary>The detail was left: what to tell on the list, or null.</summary>
    public event EventHandler<FormResult?>? Closed;

    public ComputerEntry? Entry => _entry;

    public SummaryView Summary => _summary;

    public IReadOnlyList<StatTile> Tiles => _tiles.Children.OfType<StatTile>().ToList();

    public Button RemoveButton => _removeButton;

    public InfoBar Message => _message;

    public void Load(ComputerEntry entry)
    {
        _entry = entry;
        _message.Hide();
        _title.Text = entry.Name;
        _subtitle.Text = string.Join(" · ", new[]
        {
            entry.Model, entry.Os, DevicesPage.IsThisComputer(entry) ? "dieser Computer" : $"zuletzt {DevicesPage.LastSeen(entry)}",
            entry.AppVersion.Length > 0 ? $"ThixSense {entry.AppVersion}" : null,
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        _tiles.Children.Clear();
        foreach (var (icon, label, figures) in TileSpecs)
        {
            var shown = figures.Where(figure => entry.Values.ContainsKey(figure.Role))
                .Select(figure => (SensorFormat.Value(entry.Values[figure.Role].Kind, entry.Values[figure.Role].Value), figure.Caption)).ToList();
            if (shown.Count == 0 || _tiles.Children.Count >= 4)
            {
                continue;
            }

            var tile = new StatTile(icon, label, compact: true);
            tile.SetFigures(shown);
            _tiles.Children.Add(tile);
        }

        _tiles.IsVisible = _tiles.Children.Count > 0;
        _summary.Show(entry.Summary, DevicesPage.IsThisComputer(entry) ? null : entry.LastSeen);
        _removeButton.IsVisible = !DevicesPage.IsThisComputer(entry);
    }

    private async Task RemoveAsync()
    {
        if (_entry is not { } entry)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Computer entfernen?",
                $"„{entry.Name}“ verschwindet aus der Liste deines Kontos. Wenn ThixSense dort wieder seinen Status teilt, erscheint er wieder.", "Entfernen",
                isDestructive: true))
        {
            return;
        }

        try
        {
            ComputerService.Delete(entry.Id);
            Closed?.Invoke(this, new FormResult($"„{entry.Name}“ ist entfernt.", null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
