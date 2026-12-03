using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense.Controls;

/// <summary>What a row of the sensor table asks the page to do.</summary>
public enum SensorAction
{
    /// <summary>Open the detail of the sensor (a click, Enter).</summary>
    Open,
    Rename,
    Favorite,
    Tray,
    Hide,
    Alert,
    Copy,
}

/// <summary>An action of a row: what and for which sensor.</summary>
public sealed record SensorActionRequest(SensorAction Action, SensorInfo Sensor);

/// <summary>
/// The sensor table (HWiNFO's sensor window, calm): one card per piece of hardware with its sensors – the hardware on it (a SuperIO chip on the
/// mainboard) indented inside –, groups that fold (remembered: <see cref="SettingsService.RememberSensorTable"/>), the columns Sensor | Aktuell |
/// Minimum | Maximum | Durchschnitt | Verlauf with the numbers right-aligned in figures of equal width and one unit per row, a star for the
/// favourites and a menu per row (Umbenennen, Favorit, Im Infobereich, Ausblenden, Warnung anlegen, Kopieren). Two densities: normal and
/// <see cref="IsCompactDensity"/> (tight rows).
/// <para>
/// Built for many sensors at a fast interval: the rows are built once per catalog version (or when the page's filter or order changes); a tick
/// only changes the texts and sparklines of the rows that are on screen – the others are marked and catch up when they are scrolled into view.
/// Every update has the fixed size of its cell, so it never lays out the page anew.
/// </para>
/// </summary>
public sealed class SensorTree : UserControl
{
    public const double StarWidth = 30;
    private const double CardPaddingX = 8;

    private readonly Grid _header;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _body = new() { Spacing = 12, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock _empty = new() { Margin = new Thickness(4, 18), IsVisible = false };
    private readonly List<SensorRow> _rows = [];
    private readonly Dictionary<string, SensorRow> _rowsByKey = [];
    private readonly List<GroupHeader> _groups = [];
    private SensorSnapshot _snapshot = SensorSnapshot.Empty;
    private long _builtVersion = -1;
    private bool _compact;
    private int _focused = -1;

    public SensorTree(string name)
    {
        Focusable = true;
        _header = ColumnGrid(compact: false);
        _header.Margin = new Thickness(CardPaddingX + 1, 0, CardPaddingX + 1, 8);
        BuildHeader();
        _scroll = new ScrollViewer
        {
            Content = _body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _scroll.ScrollChanged += (_, _) => UpdateDirtyInView();
        AutomationProperties.SetName(this, name);
        _empty.Themed("MatText.Muted");
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(_header);
        Grid.SetRow(_scroll, 1);
        grid.Children.Add(_scroll);
        Grid.SetRow(_empty, 1);
        grid.Children.Add(_empty);
        Content = grid;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>A row asks for an action (open, favourite, the row's menu …).</summary>
    public event EventHandler<SensorActionRequest>? ActionRequested;

    /// <summary>Which sensors are shown (the page's search and filters); a change needs <see cref="Rebuild"/>.</summary>
    public Func<SensorInfo, bool> Filter { get; set; } = _ => true;

    /// <summary>The order of the sensors of one hardware (the source's order, by name …); a change needs <see cref="Rebuild"/>.</summary>
    public Func<IEnumerable<SensorInfo>, IEnumerable<SensorInfo>> Order { get; set; } = sensors => sensors.OrderBy(sensor => sensor.Order);

    /// <summary>The text while no row is shown ("Kein Sensor passt zur Suche.").</summary>
    public string EmptyText
    {
        get => _empty.Text ?? "";
        set => _empty.Text = value;
    }

    /// <summary>Tight rows like HWiNFO's sensor window (the rows are built anew).</summary>
    public bool IsCompactDensity
    {
        get => _compact;
        set
        {
            if (_compact == value)
            {
                return;
            }

            _compact = value;
            _header.ColumnDefinitions = Columns(value);
            BuildHeader();
            Rebuild();
        }
    }

    /// <summary>The rows shown (in their order; folded ones included).</summary>
    public IReadOnlyList<SensorRow> Rows => _rows;

    /// <summary>The headings of the hardware (top level and the hardware on it).</summary>
    public IReadOnlyList<GroupHeader> Groups => _groups;

    /// <summary>How often the rows were built (tests: a tick must not build them).</summary>
    public int BuildCount { get; private set; }

    /// <summary>How many rows the last tick updated (only those on screen).</summary>
    public int LastUpdatedRows { get; private set; }

    /// <summary>The row with the keyboard focus, or null.</summary>
    public SensorRow? FocusedRow => _focused >= 0 && _focused < _rows.Count ? _rows[_focused] : null;

    public ScrollViewer ScrollViewer => _scroll;

    /// <summary>The row of a sensor, or null when it is not shown.</summary>
    public SensorRow? RowOf(string key) => _rowsByKey.GetValueOrDefault(key);

    /// <summary>A new snapshot: builds the rows when the catalog changed, else updates the rows on screen.</summary>
    public void Show(SensorSnapshot snapshot)
    {
        _snapshot = snapshot;
        if (snapshot.Catalog.Version != _builtVersion)
        {
            Rebuild();
            return;
        }

        UpdateInView();
    }

    /// <summary>Builds the rows anew (filter, order, density or preferences changed) and fills every one of them.</summary>
    public void Rebuild(SensorSnapshot? snapshot = null)
    {
        _snapshot = snapshot ?? _snapshot;
        var focusedKey = FocusedRow?.Sensor.Key;
        BuildCount++;
        _builtVersion = _snapshot.Catalog.Version;
        _body.Children.Clear();
        _rows.Clear();
        _rowsByKey.Clear();
        _groups.Clear();
        var catalog = _snapshot.Catalog;
        var collapsed = SettingsService.Get().SensorTable.CollapsedHardware.ToHashSet();
        var keys = catalog.Hardware.Select(hardware => hardware.Key).ToHashSet();
        foreach (var top in catalog.Hardware.Where(hardware => hardware.ParentKey is null || !keys.Contains(hardware.ParentKey)))
        {
            var card = BuildCard(top, catalog, collapsed);
            if (card is not null)
            {
                _body.Children.Add(card);
            }
        }

        _empty.IsVisible = _rows.Count == 0 && EmptyText.Length > 0;
        _focused = focusedKey is null ? -1 : _rows.FindIndex(row => row.Sensor.Key == focusedKey);
        MarkFocus();
        foreach (var row in _rows)
        {
            row.Update(_snapshot.StatsOf(row.Sensor.Key), SensorHub.History(row.Sensor.Key));
        }

        LastUpdatedRows = _rows.Count;
    }

    /// <summary>Folds or unfolds a hardware group (remembered for this computer).</summary>
    public void ToggleGroup(string hardwareKey)
    {
        var header = _groups.FirstOrDefault(group => group.Hardware.Key == hardwareKey);
        if (header is null)
        {
            return;
        }

        header.IsCollapsed = !header.IsCollapsed;
        ApplyCollapse();
        SettingsService.RememberSensorTable(table => table with
        {
            CollapsedHardware = header.IsCollapsed
                ? [.. table.CollapsedHardware, hardwareKey]
                : table.CollapsedHardware.Where(key => key != hardwareKey).ToList(),
        });
        UpdateDirtyInView();
    }

    /// <summary>The menu of a row (built when it opens: one menu, not one per row).</summary>
    public ContextMenu MenuFor(SensorInfo sensor)
    {
        var preference = SensorPreferenceService.Of(sensor.Key);
        MenuItem Item(string text, string icon, SensorAction action)
        {
            var item = new MenuItem { Header = text, Icon = new MatIcon { Icon = icon, Size = 16 } };
            item.Click += (_, _) => ActionRequested?.Invoke(this, new SensorActionRequest(action, sensor));
            return item;
        }

        return new ContextMenu
        {
            Items =
            {
                Item("Details öffnen", "arrow-right", SensorAction.Open),
                Item("Umbenennen …", "edit", SensorAction.Rename),
                new Separator(),
                Item(preference.IsFavorite ? "Aus den Favoriten nehmen" : "Zu den Favoriten", "star", SensorAction.Favorite),
                Item(preference.ShowInTray ? "Nicht mehr im Infobereich" : "Im Infobereich zeigen", "pin", SensorAction.Tray),
                Item(preference.IsHidden ? "Wieder einblenden" : "Ausblenden", preference.IsHidden ? "eye" : "eye-off", SensorAction.Hide),
                new Separator(),
                Item("Warnung anlegen …", "bell", SensorAction.Alert),
                Item("Kopieren", "copy", SensorAction.Copy),
            },
        };
    }

    /// <summary>Moves the keyboard focus to a row (tests, the page after a rebuild).</summary>
    public void FocusRow(string key)
    {
        _focused = _rows.FindIndex(row => row.Sensor.Key == key);
        MarkFocus();
        FocusedRow?.BringIntoView();
    }

    private Border? BuildCard(HardwareInfo hardware, SensorCatalog catalog, HashSet<string> collapsed)
    {
        var parts = new List<(HardwareInfo Hardware, IReadOnlyList<SensorInfo> Sensors, int Depth)> { (hardware, Shown(hardware, catalog), 0) };
        parts.AddRange(catalog.Hardware.Where(child => child.ParentKey == hardware.Key).Select(child => (child, Shown(child, catalog), 1)));
        if (parts.All(part => part.Sensors.Count == 0))
        {
            return null;
        }

        var content = new StackPanel();
        foreach (var (part, sensors, depth) in parts)
        {
            if (depth > 0 && sensors.Count == 0)
            {
                continue;
            }

            var count = depth == 0 ? parts.Sum(item => item.Sensors.Count) : sensors.Count;
            var header = new GroupHeader(part, depth, count, _compact) { IsCollapsed = collapsed.Contains(part.Key) };
            header.Click += (_, _) => ToggleGroup(part.Key);
            _groups.Add(header);
            content.Children.Add(header);
            foreach (var sensor in sensors)
            {
                var row = new SensorRow(sensor, depth, _compact, this);
                header.Rows.Add(row);
                _rows.Add(row);
                _rowsByKey[sensor.Key] = row;
                content.Children.Add(row);
            }

            if (depth == 0)
            {
                foreach (var child in parts.Skip(1))
                {
                    header.Children.Add(child.Hardware.Key);
                }
            }
        }

        var card = new Border { Child = content, Padding = new Thickness(0), ClipToBounds = true }.Themed("MatCard");
        ApplyCollapse(content);
        return card;
    }

    private IReadOnlyList<SensorInfo> Shown(HardwareInfo hardware, SensorCatalog catalog) =>
        Order(catalog.Sensors.Where(sensor => sensor.HardwareKey == hardware.Key && Filter(sensor))).ToList();

    private void ApplyCollapse()
    {
        foreach (var card in _body.Children.OfType<Border>())
        {
            if (card.Child is StackPanel content)
            {
                ApplyCollapse(content);
            }
        }
    }

    /// <summary>A folded group hides its rows and the hardware on it; a folded child hides only its own rows.</summary>
    private void ApplyCollapse(StackPanel content)
    {
        var headers = content.Children.OfType<GroupHeader>().ToList();
        var top = headers.FirstOrDefault(header => header.Depth == 0);
        foreach (var header in headers)
        {
            var parentFolded = header.Depth > 0 && top is { IsCollapsed: true };
            header.IsVisible = !parentFolded;
            foreach (var row in header.Rows)
            {
                row.IsVisible = !parentFolded && !header.IsCollapsed;
            }
        }
    }

    /// <summary>The rows on screen get the values of the snapshot; the others are marked to catch up when they come into view.</summary>
    private void UpdateInView()
    {
        var updated = 0;
        var all = _scroll.Viewport.Height <= 0;
        foreach (var row in _rows)
        {
            if (!row.IsVisible)
            {
                row.IsDirty = true;
                continue;
            }

            if (all || IsInView(row))
            {
                row.Update(_snapshot.StatsOf(row.Sensor.Key), SensorHub.History(row.Sensor.Key));
                updated++;
            }
            else
            {
                row.IsDirty = true;
            }
        }

        LastUpdatedRows = updated;
    }

    private void UpdateDirtyInView()
    {
        foreach (var row in _rows.Where(row => row.IsDirty && row.IsVisible && IsInView(row)))
        {
            row.Update(_snapshot.StatsOf(row.Sensor.Key), SensorHub.History(row.Sensor.Key));
        }
    }

    private bool IsInView(Control row)
    {
        if (row.TranslatePoint(default, _scroll) is not { } point)
        {
            return false;
        }

        return point.Y + row.Bounds.Height >= -40 && point.Y <= _scroll.Viewport.Height + 40;
    }

    internal void Request(SensorAction action, SensorInfo sensor) => ActionRequested?.Invoke(this, new SensorActionRequest(action, sensor));

    internal void RowPressed(SensorRow row)
    {
        _focused = _rows.IndexOf(row);
        MarkFocus();
        Focus(NavigationMethod.Pointer);
    }

    internal void OpenMenu(SensorRow row)
    {
        _focused = _rows.IndexOf(row);
        MarkFocus();
        MenuFor(row.Sensor).Open(row);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox or Button || _rows.Count == 0)
        {
            return;
        }

        var visible = _rows.Select((row, index) => (row, index)).Where(item => item.row.IsVisible).Select(item => item.index).ToList();
        if (visible.Count == 0)
        {
            return;
        }

        var position = visible.IndexOf(_focused);
        int? next = e.Key switch
        {
            Key.Down => visible[Math.Min(visible.Count - 1, position + 1)],
            Key.Up => visible[Math.Max(0, position < 0 ? 0 : position - 1)],
            Key.Home => visible[0],
            Key.End => visible[^1],
            Key.PageDown => visible[Math.Min(visible.Count - 1, Math.Max(0, position) + 12)],
            Key.PageUp => visible[Math.Max(0, position - 12)],
            _ => null,
        };
        if (next is { } index)
        {
            e.Handled = true;
            _focused = index;
            MarkFocus();
            _rows[index].BringIntoView();
            return;
        }

        if (FocusedRow is not { } focused)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Request(SensorAction.Open, focused.Sensor);
                break;
            case Key.Space:
                e.Handled = true;
                Request(SensorAction.Favorite, focused.Sensor);
                break;
            case Key.F2:
                e.Handled = true;
                Request(SensorAction.Rename, focused.Sensor);
                break;
            case Key.Apps:
            case Key.F10 when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                e.Handled = true;
                OpenMenu(focused);
                break;
            case Key.C when e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier):
                e.Handled = true;
                Request(SensorAction.Copy, focused.Sensor);
                break;
        }
    }

    private void MarkFocus()
    {
        for (var index = 0; index < _rows.Count; index++)
        {
            _rows[index].IsFocusedRow = index == _focused;
        }
    }

    private void BuildHeader()
    {
        _header.Children.Clear();
        string[] titles = ["Sensor", "Aktuell", "Minimum", "Maximum", "Durchschnitt", "Verlauf"];
        for (var index = 0; index < titles.Length; index++)
        {
            var text = new TextBlock
            {
                Text = titles[index],
                FontSize = MatTokens.Type.FsXs,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = index is > 0 and < 5 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = index == 5 ? new Thickness(16, 0, 0, 0) : default,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }.Themed("MatText.Muted");
            Grid.SetColumn(text, index + 1);
            _header.Children.Add(text);
        }
    }

    /// <summary>The columns of the header and of every row: star, name, four values, sparkline.</summary>
    internal static Grid ColumnGrid(bool compact) => new() { ColumnDefinitions = Columns(compact) };

    private static ColumnDefinitions Columns(bool compact)
    {
        var value = compact ? 96 : 112;
        return
        [
            new ColumnDefinition(StarWidth, GridUnitType.Pixel), new ColumnDefinition(1, GridUnitType.Star),
            new ColumnDefinition(value, GridUnitType.Pixel), new ColumnDefinition(value, GridUnitType.Pixel),
            new ColumnDefinition(value, GridUnitType.Pixel), new ColumnDefinition(value, GridUnitType.Pixel),
            new ColumnDefinition(compact ? 104 : 128, GridUnitType.Pixel),
        ];
    }
}

/// <summary>The heading of a piece of hardware in the sensor table: fold mark, icon, name, kind and the count of its sensors; a click folds it.</summary>
public sealed class GroupHeader : Button
{
    private readonly MatIcon _chevron = new() { Size = 16 };
    private bool _collapsed;

    public GroupHeader(HardwareInfo hardware, int depth, int count, bool compact)
    {
        Hardware = hardware;
        Depth = depth;
        this.Themed("MatButton.Ghost");
        this.Use(ForegroundProperty, "Mat.Text");
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        CornerRadius = new CornerRadius(0);
        MinHeight = compact ? 30 : depth == 0 ? 46 : 38;
        Padding = new Thickness(12 + depth * 22, 0, 16, 0);
        if (depth > 0)
        {
            BorderThickness = new Thickness(0, 1, 0, 0);
            this.Use(BorderBrushProperty, "Mat.Border");
        }

        _chevron.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        var icon = new MatIcon { Icon = Texts.HardwareIcon(hardware.Kind), Size = depth == 0 ? 18 : 16 }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var name = new TextBlock
        {
            Text = hardware.Name,
            FontWeight = FontWeight.SemiBold,
            FontSize = depth == 0 && !compact ? MatTokens.Type.FsMd + 1 : MatTokens.Type.FsMd,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var detail = new TextBlock
        {
            Text = $"{SensorFormat.HardwareKindName(hardware.Kind)} · {Texts.Count(count, "Sensor", "Sensoren")}",
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatText.Muted");
        detail.TextWrapping = TextWrapping.NoWrap;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(_chevron);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);
        Grid.SetColumn(detail, 3);
        grid.Children.Add(detail);
        Content = grid;
        Update();
    }

    public HardwareInfo Hardware { get; }

    /// <summary>0: hardware of its own (a card), 1: hardware on it (indented).</summary>
    public int Depth { get; }

    /// <summary>The rows of this hardware's own sensors.</summary>
    public List<SensorRow> Rows { get; } = [];

    /// <summary>The keys of the hardware on it (they fold with it).</summary>
    public List<string> Children { get; } = [];

    public bool IsCollapsed
    {
        get => _collapsed;
        set
        {
            _collapsed = value;
            Update();
        }
    }

    protected override Type StyleKeyOverride => typeof(Button);

    private void Update()
    {
        _chevron.Icon = _collapsed ? "chevron-right" : "chevron-down";
        AutomationProperties.SetName(this, $"{Hardware.Name} ({(_collapsed ? "eingeklappt" : "ausgeklappt")})");
    }
}

/// <summary>
/// One sensor in the sensor table: the star of a favourite, the name (with quiet marks for "im Infobereich" and "ausgeblendet"), the current
/// value, minimum, maximum and average in one unit, and the sparkline of its history. <see cref="Update"/> changes only texts and the line.
/// </summary>
public sealed class SensorRow : Border
{
    private readonly SensorTree _tree;
    private readonly Button _star;
    private readonly MatIcon _starIcon = new() { Icon = "star", Size = 15 };
    private readonly TextBlock _name;
    private readonly MatIcon _trayMark = new() { Icon = "pin", Size = 13, IsVisible = false, Margin = new Thickness(8, 0, 0, 0) };
    private readonly MatIcon _hiddenMark = new() { Icon = "eye-off", Size = 13, IsVisible = false, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock[] _values = new TextBlock[4];
    private readonly Sparkline _sparkline;
    private bool _hovered;
    private bool _focusedRow;
    private bool _favorite;

    internal SensorRow(SensorInfo sensor, int depth, bool compact, SensorTree tree)
    {
        Sensor = sensor;
        _tree = tree;
        Height = compact ? 25 : 34;
        BorderThickness = new Thickness(0, 1, 0, 0);
        this.Use(BorderBrushProperty, "Mat.Border");
        Padding = new Thickness(8, 0, 8, 0);
        Cursor = new Cursor(StandardCursorType.Hand);
        var grid = SensorTree.ColumnGrid(compact);
        var fontSize = compact ? MatTokens.Type.FsSm : MatTokens.Type.FsMd;

        _star = new Button { Width = 26, Height = compact ? 22 : 26, Padding = new Thickness(0), Content = _starIcon, Focusable = false, VerticalAlignment = VerticalAlignment.Center }
            .Themed("MatButton.Icon");
        _star.Click += (_, _) => _tree.Request(SensorAction.Favorite, Sensor);
        grid.Children.Add(_star);

        _name = new TextBlock { FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _trayMark.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        _hiddenMark.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        ToolTip.SetTip(_trayMark, "Im Infobereich");
        ToolTip.SetTip(_hiddenMark, "Ausgeblendet");
        var name = new DockPanel { Margin = new Thickness(4 + depth * 22, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        // the name first (shortened when it must), its quiet marks right after it
        DockPanel.SetDock(_name, Dock.Left);
        DockPanel.SetDock(_trayMark, Dock.Left);
        DockPanel.SetDock(_hiddenMark, Dock.Left);
        name.Children.Add(_name);
        name.Children.Add(_trayMark);
        name.Children.Add(_hiddenMark);
        name.Children.Add(new Panel());
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        for (var index = 0; index < 4; index++)
        {
            var value = new TextBlock
            {
                FontSize = fontSize,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontFeatures = Ui.TabularFigures,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }.Use(TextBlock.ForegroundProperty, index == 0 ? "Mat.Text" : "Mat.TextMuted");
            if (index == 0)
            {
                value.FontWeight = FontWeight.SemiBold;
            }

            _values[index] = value;
            Grid.SetColumn(value, index + 2);
            grid.Children.Add(value);
        }

        _sparkline = new Sparkline
        {
            Height = compact ? 14 : 20,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ColorIndex = Texts.ColorOf(sensor.Kind),
            Thickness = compact ? 1.25 : 1.5,
        };
        if (Texts.IsPercent(sensor.Kind))
        {
            (_sparkline.Floor, _sparkline.Ceiling) = (0, 100);
        }

        Grid.SetColumn(_sparkline, 6);
        grid.Children.Add(_sparkline);
        Child = grid;
        ContextRequested += (_, e) =>
        {
            e.Handled = true;
            _tree.OpenMenu(this);
        };
        ApplyPreference();
        Paint();
    }

    public SensorInfo Sensor { get; }

    /// <summary>The row has values of an older tick (it was off screen).</summary>
    public bool IsDirty { get; set; }

    public bool IsFavorite => _favorite;

    public string NameText => _name.Text ?? "";

    public string CurrentText => _values[0].Text ?? "";

    public string MinimumText => _values[1].Text ?? "";

    public string MaximumText => _values[2].Text ?? "";

    public string AverageText => _values[3].Text ?? "";

    public Button StarButton => _star;

    public Sparkline Sparkline => _sparkline;

    internal bool IsFocusedRow
    {
        get => _focusedRow;
        set
        {
            _focusedRow = value;
            Paint();
        }
    }

    /// <summary>The values of a tick and the history (texts and the line only).</summary>
    public void Update(SensorStats? stats, IReadOnlyList<(DateTimeOffset Time, double Value)> history)
    {
        IsDirty = false;
        if (stats is not { } value)
        {
            foreach (var text in _values)
            {
                text.Text = "–";
            }
        }
        else
        {
            var reference = Math.Max(Math.Abs(value.Maximum), Math.Abs(value.Minimum));
            _values[0].Text = SensorFormat.ValueScaled(Sensor.Kind, value.Current, reference);
            _values[1].Text = SensorFormat.ValueScaled(Sensor.Kind, value.Minimum, reference);
            _values[2].Text = SensorFormat.ValueScaled(Sensor.Kind, value.Maximum, reference);
            _values[3].Text = SensorFormat.ValueScaled(Sensor.Kind, value.Average, reference);
        }

        _sparkline.SetValues(history);
        AutomationProperties.SetName(this, $"{NameText}: {CurrentText}");
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hovered = true;
        Paint();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hovered = false;
        Paint();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _tree.RowPressed(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left && !e.Handled)
        {
            e.Handled = true;
            _tree.Request(SensorAction.Open, Sensor);
        }
    }

    private void ApplyPreference()
    {
        var preference = SensorPreferenceService.Of(Sensor.Key);
        _favorite = preference.IsFavorite;
        _name.Text = SensorPreferenceService.DisplayName(Sensor);
        _name.Use(TextBlock.ForegroundProperty, preference.IsHidden ? "Mat.TextFaint" : "Mat.Text");
        _trayMark.IsVisible = preference.ShowInTray;
        _hiddenMark.IsVisible = preference.IsHidden;
        _starIcon.IsFilled = _favorite;
        _starIcon.Use(MatIcon.ForegroundProperty, _favorite ? "Mat.AccentText" : "Mat.TextFaint");
        var starName = _favorite ? "Aus den Favoriten nehmen" : "Zu den Favoriten";
        AutomationProperties.SetName(_star, starName);
        ToolTip.SetTip(_star, starName);
        ToolTip.SetTip(_name, Sensor.Name != _name.Text ? $"{_name.Text} (Quelle: {Sensor.Name})" : null);
    }

    /// <summary>The row's background: the card, a step darker under the pointer, the tint of the accent with the keyboard focus.</summary>
    private void Paint()
    {
        this.Use(BackgroundProperty, _focusedRow ? "Mat.AccentSoft" : _hovered ? "Mat.Surface2" : "Mat.Surface");
        _star.Opacity = _favorite || _hovered || _focusedRow ? 1 : 0;
    }
}
