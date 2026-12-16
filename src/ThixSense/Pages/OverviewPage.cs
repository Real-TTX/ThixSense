using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// The overview: a tile per hardware group – Prozessor, Grafikkarte, Arbeitsspeicher, Laufwerke, Netzwerk and Akku (only what this computer has)
/// – with the values of their roles large, the other values small and a sparkline of the history; below them the favourites (a click opens the
/// sensor). When the source reads less than everything (Windows without the sensor service) a hint says so, with the way to Einstellungen ›
/// Sensoren. The tiles are built once per catalog and updated in place at every tick.
/// </summary>
public sealed class OverviewPage : UserControl, ISensePage
{
    private static TileSpec[] Specs =>
    [
        new("activity", T("Prozessor", "Processor"), [(SensorRole.CpuTemperature, T("Temperatur", "Temperature")), (SensorRole.CpuLoad, T("Auslastung", "Load"))],
            [(SensorRole.CpuPower, T("Leistung", "Power")), (SensorRole.CpuClock, T("Takt", "Clock")), (SensorRole.FanSpeed, T("Lüfter", "Fan")), (SensorRole.SystemPower, "System"),
                (SensorRole.MotherboardTemperature, T("Mainboard", "Motherboard"))], SensorRole.CpuLoad),
        new("monitor", T("Grafikkarte", "Graphics card"), [(SensorRole.GpuTemperature, T("Temperatur", "Temperature")), (SensorRole.GpuLoad, T("Auslastung", "Load"))],
            [(SensorRole.GpuPower, T("Leistung", "Power")), (SensorRole.GpuMemoryLoad, T("Grafikspeicher", "GPU memory"))], SensorRole.GpuLoad),
        new("layers", T("Arbeitsspeicher", "Memory"), [(SensorRole.MemoryLoad, T("Belegt", "Used")), (SensorRole.MemoryUsed, T("In Gebrauch", "In use"))], [], SensorRole.MemoryLoad),
        new("hard-drive", T("Laufwerke", "Drives"), [(SensorRole.DriveTemperature, T("Temperatur", "Temperature")), (SensorRole.DriveActivity, T("Aktivität", "Activity"))], [], SensorRole.DriveTemperature),
        new("network", T("Netzwerk", "Network"), [(SensorRole.NetworkDownload, T("Empfangen", "Received")), (SensorRole.NetworkUpload, T("Gesendet", "Sent"))], [], SensorRole.NetworkDownload),
        new("power", T("Akku", "Battery"), [(SensorRole.BatteryCharge, T("Ladung", "Charge")), (SensorRole.BatteryPower, T("Leistung", "Power"))], [], SensorRole.BatteryCharge),
    ];

    private readonly TextBlock _subtitle = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly TilePanel _tiles = new() { MinTileWidth = 250, Spacing = 16 };
    private readonly TilePanel _favorites = new() { MinTileWidth = 190, Spacing = 16 };
    private readonly Border _noFavorites;
    private readonly Button _manage = new Button { Content = T("Verwalten", "Manage"), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Link");
    private readonly List<(TileSpec Spec, StatTile Tile, Sparkline Line)> _hardwareTiles = [];
    private readonly List<(SensorInfo Sensor, StatTile Tile, Sparkline Line)> _favoriteTiles = [];
    private long _builtVersion = -1;
    private bool _favoritesChanged = true;

    public OverviewPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _subtitle.Themed("MatText.Muted");
        Message.Margin = new Thickness(0, 0, 0, 16);

        var toSensors = PageLayout.Button("star", T("Favoriten wählen", "Choose favorites"));
        toSensors.Click += (_, _) => Window?.ShowSensors(onlyFavorites: false);
        _noFavorites = new Border
        {
            Padding = new Thickness(20, 16),
            Child = new DockPanel
            {
                Children =
                {
                    Docked(toSensors, Dock.Right),
                    new TextBlock
                    {
                        Text = T("Markiere Sensoren mit dem Stern: sie erscheinen hier, in der Kompaktansicht und im Infobereich.",
                            "Mark sensors with the star: they appear here, in the compact view and in the notification area."),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 16, 0),
                    }.Themed("MatText.Muted"),
                },
            },
        }.Themed("MatCard");

        var manage = _manage;
        manage.Click += (_, _) => Window?.ShowSensors(onlyFavorites: true);
        var favoritesHeading = new DockPanel { Margin = new Thickness(0, 30, 0, 0), Children = { Docked(manage, Dock.Right), PageLayout.Section(T("Favoriten", "Favorites")) } };

        var page = new StackPanel
        {
            Margin = PageLayout.PageMargin,
            Children =
            {
                new TextBlock { Text = T("Übersicht", "Overview"), Margin = new Thickness(0, 0, 0, 4) }.Themed("MatText.PageTitle"),
                _subtitle,
                Message,
                _tiles,
                favoritesHeading,
                _favorites,
                _noFavorites,
            },
        };
        Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        HubFollower.Attach(this, Show);
        SystemInfoService.Changed += (_, _) => Ui.Post(() =>
        {
            if (IsAttached)
            {
                Show(SensorHub.Current);
            }
        });
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == Core.Infrastructure.EntityKind.Preferences)
            {
                Ui.Post(() =>
                {
                    _favoritesChanged = true;
                    if (IsAttached)
                    {
                        Show(SensorHub.Current);
                    }
                });
            }
        };
    }

    /// <summary>The message of the page: the state of the source when it reads less than everything (tests).</summary>
    public InfoBar Message { get; } = new();

    /// <summary>The tiles of the hardware shown (tests).</summary>
    public IReadOnlyList<StatTile> HardwareTiles => _hardwareTiles.Where(item => item.Tile.IsVisible).Select(item => item.Tile).ToList();

    /// <summary>The tiles of the favourites (tests).</summary>
    public IReadOnlyList<StatTile> FavoriteTiles => _favoriteTiles.Select(item => item.Tile).ToList();

    private MainWindow? Window => Ui.WindowOf(this) as MainWindow;

    private bool IsAttached => this.GetVisualRoot() is not null;

    public void Refresh()
    {
        _favoritesChanged = true;
        Show(SensorHub.Current);
    }

    /// <summary>The line under the title: the computer, its system and model – while the summary is read, the name and "wird eingelesen".</summary>
    public string SubtitleText => _subtitle.Text ?? "";

    private void Show(SensorSnapshot snapshot)
    {
        // never waits for the summary (system_profiler takes seconds on a Mac): without it the page shows the sensors and says it reads the rest
        var summary = SystemInfoService.TryGet();
        _subtitle.Text = string.Join(" · ", new[]
        {
            summary?.Computer?.Name ?? Core.Infrastructure.AppInfo.MachineName,
            summary is null ? T("Systemdaten werden eingelesen …", "Reading system data …") : null,
            summary?.Os is { } os ? $"{os.Name} {os.Version}".Trim() : null,
            summary?.Computer?.Model,
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        ShowSource(snapshot.Status, snapshot.Catalog.Sensors.Count);
        if (snapshot.Catalog.Version != _builtVersion)
        {
            _builtVersion = snapshot.Catalog.Version;
            BuildTiles(snapshot.Catalog);
            _favoritesChanged = true;
        }

        if (_favoritesChanged)
        {
            _favoritesChanged = false;
            BuildFavorites(snapshot.Catalog);
        }

        UpdateTiles(snapshot, summary);
        UpdateFavorites(snapshot);
    }

    /// <summary>A hint when the source reads less than everything, with the way to the settings of the sensors.</summary>
    private void ShowSource(SourceStatus status, int sensors)
    {
        if (status.State == SourceState.Full)
        {
            Message.Hide();
            return;
        }

        var text = status.Hint is { Length: > 0 } hint ? $"{status.Message} {hint}" : status.Message;
        Message.Show(text, status.State == SourceState.Unavailable && sensors == 0 ? InfoSeverity.Warning : InfoSeverity.Info, T("Einstellungen › Sensoren", "Settings › Sensors"),
            () => Window?.ShowSettings(SettingsPage.SensorsTab), "settings");
    }

    private void BuildTiles(SensorCatalog catalog)
    {
        _tiles.Children.Clear();
        _hardwareTiles.Clear();
        foreach (var spec in Specs)
        {
            var first = spec.Big.Select(figure => catalog.FindRole(figure.Role)).FirstOrDefault(sensor => sensor is not null);
            if (first is null)
            {
                continue;
            }

            var tile = new StatTile(spec.Icon, spec.Label) { Padding = new Thickness(18, 16) };
            var line = new Sparkline { Height = 40, ColorIndex = Texts.ColorOf(catalog.FindRole(spec.Spark)?.Kind ?? first.Kind), Margin = new Thickness(0, 8, 0, 0) };
            if (catalog.FindRole(spec.Spark) is { } spark && Texts.IsPercent(spark.Kind))
            {
                (line.Floor, line.Ceiling) = (0, 100);
            }

            tile.Extra = line;
            tile.Aside = catalog.FindHardware(first.HardwareKey)?.Name ?? "";
            var hardwareKey = first.HardwareKey;
            tile.Clicked += (_, _) => Window?.ShowSensors(hardwareKey: hardwareKey);
            _tiles.Children.Add(tile);
            _hardwareTiles.Add((spec, tile, line));
        }
    }

    private void UpdateTiles(SensorSnapshot snapshot, SystemSummary? summary)
    {
        var catalog = snapshot.Catalog;
        foreach (var (spec, tile, line) in _hardwareTiles)
        {
            tile.SetFigures(spec.Big.Where(figure => catalog.FindRole(figure.Role) is not null)
                .Select(figure => (Text(snapshot, figure.Role), figure.Caption)).ToList());
            var small = spec.Small.Where(item => catalog.FindRole(item.Role) is not null).Select(item => (item.Caption, Text(snapshot, item.Role))).ToList();
            small.AddRange(Extra(spec, summary, catalog));
            tile.SetFacts(small);
            if (catalog.FindRole(spec.Spark) is { } spark)
            {
                line.SetValues(SensorHub.History(spark.Key));
            }
        }
    }

    /// <summary>What the summary adds to a tile: the size of the memory, the count of drives, the health of the battery.</summary>
    private static IEnumerable<(string Label, string Value)> Extra(TileSpec spec, SystemSummary? summary, SensorCatalog catalog)
    {
        // by the icon of the tile, not by its label (a text of the language in force)
        switch (spec.Icon)
        {
            case "layers" when summary?.Memory is { TotalBytes: > 0 } memory:
                yield return (T("Gesamt", "Total"), $"{Ui.FormatSize(memory.TotalBytes)}{(memory.Type is { Length: > 0 } type ? " " + type : "")}");
                break;
            case "hard-drive":
                yield return (T("Laufwerke", "Drives"), Ui.FormatCount(catalog.Hardware.Count(hardware => hardware.Kind == HardwareKind.Storage)));
                break;
            case "power" when summary?.Battery is { HealthPercent: { } health }:
                yield return (T("Zustand", "Health"), $"{health:0} %");
                break;
        }
    }

    private void BuildFavorites(SensorCatalog catalog)
    {
        _favorites.Children.Clear();
        _favoriteTiles.Clear();
        foreach (var sensor in SensorPreferenceService.Favorites(catalog))
        {
            var tile = new StatTile(Texts.KindIcon(sensor.Kind), SensorPreferenceService.DisplayName(sensor), compact: true);
            var line = new Sparkline { Height = 30, ColorIndex = Texts.ColorOf(sensor.Kind), Margin = new Thickness(0, 4, 0, 0) };
            if (Texts.IsPercent(sensor.Kind))
            {
                (line.Floor, line.Ceiling) = (0, 100);
            }

            tile.Extra = line;
            var key = sensor.Key;
            tile.Clicked += (_, _) => Window?.ShowSensor(key);
            ToolTip.SetTip(tile, Texts.SensorPath(sensor, catalog));
            _favorites.Children.Add(tile);
            _favoriteTiles.Add((sensor, tile, line));
        }

        _favorites.IsVisible = _favoriteTiles.Count > 0;
        _noFavorites.IsVisible = _favoriteTiles.Count == 0;
        _manage.IsVisible = _favoriteTiles.Count > 0;
    }

    private void UpdateFavorites(SensorSnapshot snapshot)
    {
        foreach (var (sensor, tile, line) in _favoriteTiles)
        {
            if (snapshot.StatsOf(sensor.Key) is { } stats)
            {
                var reference = Math.Max(Math.Abs(stats.Maximum), Math.Abs(stats.Minimum));
                tile.Value = SensorFormat.Value(sensor.Kind, stats.Current);
                tile.Detail = $"Min {SensorFormat.ValueScaled(sensor.Kind, stats.Minimum, reference)}  ·  Max {SensorFormat.ValueScaled(sensor.Kind, stats.Maximum, reference)}";
            }
            else
            {
                tile.Value = "–";
                tile.Detail = "";
            }

            line.SetValues(SensorHub.History(sensor.Key));
        }
    }

    private static string Text(SensorSnapshot snapshot, SensorRole role) =>
        snapshot.Catalog.FindRole(role) is { } sensor && snapshot.ValueOf(sensor.Key) is { } value ? SensorFormat.Value(sensor, value) : "–";

    private static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    /// <summary>A tile: its icon and label, the roles shown large (with their captions), the roles shown small and the role of the sparkline.</summary>
    private sealed record TileSpec(string Icon, string Label, (SensorRole Role, string Caption)[] Big, (SensorRole Role, string Caption)[] Small, SensorRole Spark);
}
