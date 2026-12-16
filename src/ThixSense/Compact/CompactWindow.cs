using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Compact;

/// <summary>
/// The compact view: a small borderless window with round corners that stays in front of everything (setting), see-through as far as the
/// setting says, with the favourite sensors – name, value, optionally minimum and maximum and the hardware, a sparkline – in one to three
/// columns and three sizes. Dragged anywhere; its place is remembered (<see cref="SettingsService.RememberCompactPosition"/>) and kept when the whole
/// window lies on the screens that are there. A right click opens its menu: Hauptfenster öffnen, Größe, Spalten, Grafiken, Minimum und Maximum, Immer im Vordergrund,
/// Schließen. One window at a time (<see cref="Toggle"/>), opened from the title bar, the page Sensoren, the tray and at the start (setting).
/// Windows and macOS alike: no native code.
/// </summary>
public sealed class CompactWindow : MatWindow
{
    private static CompactWindow? _current;

    private readonly Border _frame;
    private readonly Grid _items = new();
    private readonly Button _close;
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<CompactItem> _cells = [];
    private long _builtVersion = -1;
    private bool _needsBuild = true;

    private CompactWindow()
    {
        Title = T("ThixSense – Kompaktansicht", "ThixSense – Compact view");
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = null;

        _close = new Button { Width = 22, Height = 22, Padding = new Thickness(0), Content = new MatIcon { Icon = "x", Size = 13 }, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0) }.Themed("MatButton.Icon");
        AutomationProperties.SetName(_close, T("Kompaktansicht schließen", "Close compact view"));
        ToolTip.SetTip(_close, T("Schließen", "Close"));
        _close.Click += (_, _) => Close();

        _frame = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = _items,
            ClipToBounds = true,
        };
        _frame.Use(Border.BackgroundProperty, "Mat.Surface");
        _frame.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        _frame.Use(Border.CornerRadiusProperty, "Mat.RadiusXl");
        Content = new Panel { Children = { _frame, _close } };
        ContextMenu = new ContextMenu();
        ContextMenu.Opening += (_, _) => FillMenu(ContextMenu);

        PointerPressed += OnPointerPressed;
        PointerEntered += (_, _) => _close.IsVisible = true;
        PointerExited += (_, _) => _close.IsVisible = false;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        PositionChanged += (_, _) =>
        {
            _positionTimer.Stop();
            _positionTimer.Start();
        };
        _positionTimer.Tick += (_, _) =>
        {
            _positionTimer.Stop();
            RememberPosition();
        };
        Opened += (_, _) => Place();
        Closing += (_, _) => RememberPosition();
        HubFollower.Attach(_frame, Update);
        SettingsService.Changed += OnSettingsChanged;
        DataEvents.Changed += OnDataChanged;
        Closed += (_, _) =>
        {
            SettingsService.Changed -= OnSettingsChanged;
            DataEvents.Changed -= OnDataChanged;
        };
        ApplySettings();
    }

    /// <summary>Opened or closed (the title bar's button, the tray's menu).</summary>
    public static event EventHandler? OpenChanged;

    /// <summary>The window shown now, or null.</summary>
    public static CompactWindow? Current => _current;

    public static bool IsOpen => _current is { IsVisible: true };

    /// <summary>What "Hauptfenster öffnen" does (the app shows its window; tests see it).</summary>
    internal static Action OpenMainWindow { get; set; } = () => App.Instance.ShowMainWindow();

    /// <summary>The cells of the favourites (tests).</summary>
    public IReadOnlyList<CompactItem> Items => _cells;

    /// <summary>The columns of the last build (tests).</summary>
    public int Columns => _items.ColumnDefinitions.Count;

    /// <summary>Shows the compact view (makes it once).</summary>
    public static CompactWindow Open()
    {
        if (_current is null)
        {
            _current = new CompactWindow();
            _current.Closed += (_, _) =>
            {
                _current = null;
                OpenChanged?.Invoke(null, EventArgs.Empty);
            };
        }

        _current.Show();
        OpenChanged?.Invoke(null, EventArgs.Empty);
        return _current;
    }

    public static void CloseCurrent() => _current?.Close();

    /// <summary>Opens or closes the compact view.</summary>
    public static void Toggle()
    {
        if (IsOpen)
        {
            CloseCurrent();
        }
        else
        {
            Open();
        }
    }

    /// <summary>The menu of the window (a right click), built when it opens.</summary>
    public void FillMenu(ContextMenu menu)
    {
        var settings = SettingsService.Get().Compact;
        var options = SensorPreferenceService.Get().Compact;
        MenuItem Item(string text, Action run, string? icon = null, bool? isChecked = null)
        {
            var item = new MenuItem { Header = text };
            if (icon is not null)
            {
                item.Icon = new MatIcon { Icon = icon, Size = 16 };
            }

            if (isChecked is { } value)
            {
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = value;
            }

            item.Click += (_, _) => Try(run);
            return item;
        }

        MenuItem Choice(string text, bool chosen, Action run)
        {
            var item = Item(text, run);
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = chosen;
            return item;
        }

        var size = new MenuItem { Header = T("Größe", "Size") };
        size.Items.Add(Choice(T("Klein", "Small"), settings.Size == CompactSize.Small, () => SetSize(CompactSize.Small)));
        size.Items.Add(Choice(T("Mittel", "Medium"), settings.Size == CompactSize.Medium, () => SetSize(CompactSize.Medium)));
        size.Items.Add(Choice(T("Groß", "Large"), settings.Size == CompactSize.Large, () => SetSize(CompactSize.Large)));
        var columns = new MenuItem { Header = T("Spalten", "Columns") };
        for (var count = 1; count <= 3; count++)
        {
            var value = count;
            columns.Items.Add(Choice(count.ToString(SensorFormat.Culture), options.Columns == count,
                () => SensorPreferenceService.SetCompact(SensorPreferenceService.Get().Compact with { Columns = value })));
        }

        menu.Items.Clear();
        menu.Items.Add(Item(T("Hauptfenster öffnen", "Open main window"), () => OpenMainWindow(), "external"));
        menu.Items.Add(new Separator());
        menu.Items.Add(size);
        menu.Items.Add(columns);
        menu.Items.Add(Item(T("Grafiken", "Graphs"), () => SettingsService.Update(current => current with { Compact = current.Compact with { ShowGraphs = !current.Compact.ShowGraphs } }),
            isChecked: settings.ShowGraphs));
        menu.Items.Add(Item(T("Minimum und Maximum", "Minimum and maximum"),
            () => SensorPreferenceService.SetCompact(SensorPreferenceService.Get().Compact with { ShowMinMax = !SensorPreferenceService.Get().Compact.ShowMinMax }),
            isChecked: options.ShowMinMax));
        menu.Items.Add(Item(T("Hardware zeigen", "Show hardware"),
            () => SensorPreferenceService.SetCompact(SensorPreferenceService.Get().Compact with { ShowHardwareName = !SensorPreferenceService.Get().Compact.ShowHardwareName }),
            isChecked: options.ShowHardwareName));
        menu.Items.Add(Item(T("Immer im Vordergrund", "Always on top"),
            () => SettingsService.Update(current => current with { Compact = current.Compact with { AlwaysOnTop = !current.Compact.AlwaysOnTop } }),
            isChecked: settings.AlwaysOnTop));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Schließen", "Close"), Close, "x"));
    }

    /// <summary>Builds the cells anew (favourites, columns, size or options changed) and fills them.</summary>
    public void Rebuild()
    {
        _needsBuild = false;
        var snapshot = SensorHub.Current;
        _builtVersion = snapshot.Catalog.Version;
        var settings = SettingsService.Get().Compact;
        var options = SensorPreferenceService.Get().Compact;
        var favorites = SensorPreferenceService.Favorites(snapshot.Catalog);
        var size = CompactLook.Of(settings.Size);
        _items.Children.Clear();
        _items.RowDefinitions.Clear();
        _items.ColumnDefinitions.Clear();
        _cells.Clear();
        _items.ColumnSpacing = size.Gap * 1.6;
        _items.RowSpacing = size.Gap;
        if (favorites.Count == 0)
        {
            _items.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _items.Children.Add(Empty(size));
            return;
        }

        var columns = Math.Clamp(options.Columns, 1, Math.Min(3, favorites.Count));
        for (var column = 0; column < columns; column++)
        {
            _items.ColumnDefinitions.Add(new ColumnDefinition(size.CellWidth, GridUnitType.Pixel));
        }

        for (var index = 0; index < favorites.Count; index++)
        {
            if (index % columns == 0)
            {
                _items.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            }

            var cell = new CompactItem(favorites[index], snapshot.Catalog, size, settings.ShowGraphs, options.ShowMinMax, options.ShowHardwareName);
            Grid.SetRow(cell, index / columns);
            Grid.SetColumn(cell, index % columns);
            _items.Children.Add(cell);
            _cells.Add(cell);
        }

        Update(snapshot);
    }

    private void Update(SensorSnapshot snapshot)
    {
        if (_needsBuild || snapshot.Catalog.Version != _builtVersion)
        {
            Rebuild();
            return;
        }

        foreach (var cell in _cells)
        {
            cell.Update(snapshot);
        }
    }

    private Control Empty(CompactLook size)
    {
        var choose = new Button { Content = new IconLabel { Icon = "star", Text = T("Favoriten wählen", "Choose favorites") }, HorizontalAlignment = HorizontalAlignment.Left };
        choose.Click += (_, _) => App.Instance.ShowMainWindow(window => window.ShowSensors());
        return new StackPanel
        {
            Width = size.CellWidth + 40,
            Spacing = 8,
            Margin = new Thickness(0, 4, 18, 2),
            Children =
            {
                new TextBlock { Text = T("Noch keine Favoriten", "No favorites yet"), FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = T("Markiere Sensoren im Hauptfenster mit dem Stern – sie erscheinen hier.", "Mark sensors with the star in the main window – they appear here."), TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
                choose,
            },
        };
    }

    private void SetSize(CompactSize size) => SettingsService.Update(current => current with { Compact = current.Compact with { Size = size } });

    private void ApplySettings()
    {
        var settings = SettingsService.Get().Compact;
        Topmost = settings.AlwaysOnTop;
        Opacity = Math.Clamp(settings.Opacity, SettingsService.MinCompactOpacity, 1);
        _frame.Padding = CompactLook.Of(settings.Size).Padding;
        _needsBuild = true;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(() =>
    {
        ApplySettings();
        Rebuild();
    });

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (change.Kind == EntityKind.Preferences)
        {
            Ui.Post(Rebuild);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button && (e.Source as Visual)?.FindAncestorOfType<Button>() is null)
        {
            BeginMoveDrag(e);
        }
    }

    /// <summary>
    /// The remembered place when the whole window lies there on the screens connected now (MatDesktop's rule, <see cref="MatWindowPlacement.IsVisible"/> with its
    /// size now), else the top right of the main screen: a place on a screen that was unplugged or became smaller, also only partly off it, is not taken.
    /// </summary>
    private void Place()
    {
        var settings = SettingsService.Get().Compact;
        var screens = Screens.All;
        // its size from its content (SizeToContent): when it opens, Bounds can still be the size the system gave it first
        var content = (Control)Content!;
        content.Measure(Size.Infinity);
        var size = content.DesiredSize is { Width: > 0, Height: > 0 } desired ? desired : Bounds.Size;
        if (settings.X is { } x && settings.Y is { } y)
        {
            var position = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
            if (screens.Count == 0 || MatWindowPlacement.IsVisible(position.X, position.Y, size.Width, size.Height, ScreenAreas()))
            {
                Position = position;
                return;
            }
        }

        if ((Screens.Primary ?? screens.FirstOrDefault()) is { } primary)
        {
            var area = primary.WorkingArea;
            var width = (int)Math.Ceiling(Math.Max(size.Width, 200) * primary.Scaling);
            var margin = (int)(24 * primary.Scaling);
            Position = new PixelPoint(area.Right - width - margin, area.Y + margin);
        }
    }

    private void RememberPosition()
    {
        if (!IsVisible)
        {
            return;
        }

        var settings = SettingsService.Get().Compact;
        if (settings.X != Position.X || settings.Y != Position.Y)
        {
            SettingsService.RememberCompactPosition(Position.X, Position.Y);
        }
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Compact view: {exception.Message}");
        }
    }
}

/// <summary>The measures of a size of the compact view (Klein, Mittel, Groß).</summary>
internal sealed record CompactLook(double CellWidth, double ValueSize, double NameSize, double SparkHeight, double Gap, Thickness Padding)
{
    public static CompactLook Of(CompactSize size) => size switch
    {
        CompactSize.Small => new CompactLook(150, 15, 11, 16, 8, new Thickness(12, 10)),
        CompactSize.Large => new CompactLook(240, 26, 13, 32, 14, new Thickness(18, 16)),
        _ => new CompactLook(190, 20, 12, 24, 11, new Thickness(14, 12)),
    };
}

/// <summary>A favourite in the compact view: (the hardware,) its name and value, (minimum and maximum,) the sparkline.</summary>
public sealed class CompactItem : StackPanel
{
    private readonly TextBlock _value;
    private readonly TextBlock? _range;
    private readonly Sparkline? _line;

    internal CompactItem(SensorInfo sensor, SensorCatalog catalog, CompactLook look, bool graphs, bool minMax, bool hardware)
    {
        Sensor = sensor;
        Spacing = 1;
        if (hardware && catalog.FindHardware(sensor.HardwareKey) is { } part)
        {
            var hardwareName = new TextBlock { Text = part.Name, FontSize = look.NameSize - 1, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Faint");
            hardwareName.TextWrapping = TextWrapping.NoWrap;
            Children.Add(hardwareName);
        }

        var name = new TextBlock
        {
            Text = SensorPreferenceService.DisplayName(sensor),
            FontSize = look.NameSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 8, 2),
        }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _value = new TextBlock { FontSize = look.ValueSize, FontWeight = FontWeight.SemiBold, FontFeatures = Ui.TabularFigures, VerticalAlignment = VerticalAlignment.Bottom }
            .Use(TextBlock.ForegroundProperty, "Mat.Text");
        var line = new DockPanel { Children = { _value, name } };
        DockPanel.SetDock(_value, Dock.Right);
        Children.Add(line);
        if (minMax)
        {
            _range = new TextBlock { FontSize = look.NameSize - 1, FontFeatures = Ui.TabularFigures, HorizontalAlignment = HorizontalAlignment.Right }.Themed("MatText.Faint");
            _range.TextWrapping = TextWrapping.NoWrap;
            Children.Add(_range);
        }

        if (graphs)
        {
            _line = new Sparkline { Height = look.SparkHeight, ColorIndex = Texts.ColorOf(sensor.Kind), Margin = new Thickness(0, 3, 0, 0) };
            if (Texts.IsPercent(sensor.Kind))
            {
                (_line.Floor, _line.Ceiling) = (0, 100);
            }

            Children.Add(_line);
        }

        ToolTip.SetTip(this, Texts.SensorPath(sensor, catalog));
    }

    public SensorInfo Sensor { get; }

    public string ValueText => _value.Text ?? "";

    public string RangeText => _range?.Text ?? "";

    public bool HasGraph => _line is not null;

    internal void Update(SensorSnapshot snapshot)
    {
        if (snapshot.StatsOf(Sensor.Key) is { } stats)
        {
            var reference = Math.Max(Math.Abs(stats.Maximum), Math.Abs(stats.Minimum));
            _value.Text = SensorFormat.Value(Sensor.Kind, stats.Current);
            if (_range is not null)
            {
                _range.Text = $"{SensorFormat.ValueScaled(Sensor.Kind, stats.Minimum, reference)} – {SensorFormat.ValueScaled(Sensor.Kind, stats.Maximum, reference)}";
            }
        }
        else
        {
            _value.Text = "–";
        }

        _line?.SetValues(SensorHub.History(Sensor.Key));
        AutomationProperties.SetName(this, $"{SensorPreferenceService.DisplayName(Sensor)}: {_value.Text}");
    }
}
