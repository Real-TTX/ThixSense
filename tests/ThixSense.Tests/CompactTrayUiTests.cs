using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatDesktop;
using ThixSense.Compact;
using ThixSense.Core.Business;
using ThixSense.Core.Models;
using ThixSense.Tray;
using TrayIcon = ThixSense.Tray.TrayIcon;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

namespace ThixSense.Tests;

/// <summary>
/// The compact view (opened from the title bar and with Ctrl/Cmd+K, its menu, its sizes and columns, its place remembered) and the tray (the
/// favourites with their values in the menu, "Kompaktansicht", "Protokoll starten" / "stoppen", the value icons drawn only when their number
/// changes, their short numbers). The sensors are the demo desktop's.
/// </summary>
public sealed class CompactTrayUiTests : IDisposable
{
    private readonly List<string> _mainWindowOpened = [];

    public CompactTrayUiTests()
    {
        CompactWindow.OpenMainWindow = () => _mainWindowOpened.Add("open");
    }

    public void Dispose()
    {
        CompactWindow.CloseCurrent();
        CompactWindow.OpenMainWindow = () => App.Instance.ShowMainWindow();
    }

    [AvaloniaFact]
    public void The_compact_view_opens_from_the_title_bar_follows_its_menu_and_remembers_its_place()
    {
        using var data = new TestData();
        SampleData.Create();
        data.UseDemo(ticks: 5, start: Start);
        var window = Open();
        Assert.Equal("Kompaktansicht", window.CompactViewButton.GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        // the button of the title bar opens it: the six favourites with their values and sparklines, in one column
        Click(window.CompactViewButton);
        var compact = Assert.IsType<CompactWindow>(CompactWindow.Current);
        Settle(compact, waitLonger: true);
        Assert.True(CompactWindow.IsOpen);
        Assert.Equal(6, compact.Items.Count);
        Assert.Equal(1, compact.Columns);
        Assert.All(compact.Items, item => Assert.NotEqual("–", item.ValueText));
        Assert.All(compact.Items, item => Assert.True(item.HasGraph));
        Assert.True(compact.Topmost);
        Assert.Equal(0.92, compact.Opacity, 3);
        Assert.Equal(SystemDecorations.None, compact.SystemDecorations);
        Settle(window);
        Assert.Equal("Kompaktansicht schließen", window.CompactViewButton.GetValue(Avalonia.Automation.AutomationProperties.NameProperty));
        Save(compact, "compact-medium");

        // the values follow the hub
        var before = compact.Items[0].ValueText;
        Tick(count: 30);
        Settle(compact);
        Assert.NotEqual(before, compact.Items[0].ValueText);

        // its menu (a right click): every entry of DESIGN.md
        var menu = new ContextMenu();
        compact.FillMenu(menu);
        Assert.Equal(["Hauptfenster öffnen", "Größe", "Spalten", "Grafiken", "Minimum und Maximum", "Hardware zeigen", "Immer im Vordergrund", "Schließen"],
            menu.Items.OfType<MenuItem>().Select(item => item.Header as string));
        Item(menu, "Hauptfenster öffnen").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(["open"], _mainWindowOpened);
        Item(menu, "Grafiken").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Item(Item(menu, "Größe"), "Groß").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Item(Item(menu, "Spalten"), "2").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Item(menu, "Minimum und Maximum").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Item(menu, "Immer im Vordergrund").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(compact, waitLonger: true);
        var settings = SettingsService.Get().Compact;
        Assert.Equal((false, CompactSize.Large, false), (settings.ShowGraphs, settings.Size, settings.AlwaysOnTop));
        Assert.Equal((2, true), (SensorPreferenceService.Get().Compact.Columns, SensorPreferenceService.Get().Compact.ShowMinMax));
        Assert.Equal(2, compact.Columns);
        Assert.All(compact.Items, item => Assert.False(item.HasGraph));
        Assert.All(compact.Items, item => Assert.Matches(@" – ", item.RangeText));
        Assert.False(compact.Topmost);
        Save(compact, "compact-large-two-columns");

        // moved and closed: the place is remembered and taken again
        compact.Position = new PixelPoint(320, 210);
        Settle(compact);
        compact.Close();
        Settle(window);
        Assert.False(CompactWindow.IsOpen);
        Assert.Equal((320d, 210d), (SettingsService.Get().Compact.X!.Value, SettingsService.Get().Compact.Y!.Value));
        Assert.Equal("Kompaktansicht", window.CompactViewButton.GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        // Ctrl/Cmd+K in the main window opens it again, at its place, and closes it
        window.KeyPressQwerty(PhysicalKey.K, CommandModifier);
        compact = CompactWindow.Current!;
        Settle(compact, waitLonger: true);
        Assert.True(CompactWindow.IsOpen);
        if (compact.Screens.All.Count == 0 || compact.Screens.All.Any(screen => screen.WorkingArea.Contains(new PixelPoint(340, 230))))
        {
            Assert.Equal(new PixelPoint(320, 210), compact.Position);
        }

        window.KeyPressQwerty(PhysicalKey.K, CommandModifier);
        Settle(window);
        Assert.False(CompactWindow.IsOpen);

        // MatDesktop's rule: the place is taken only when the whole window lies on the screens; at the right edge of the main screen it is kept,
        // a little further, partly off it (a screen became smaller), it goes to the top right of the main screen
        var screen = window.ScreenAreas().Single(area => area.IsPrimary);
        var size = compact.Bounds.Size;
        var edge = new PixelPoint(screen.Right - (int)Math.Ceiling(size.Width * screen.Scaling) - 2, screen.Y + 300);
        SettingsService.RememberCompactPosition(edge.X, edge.Y);
        window.KeyPressQwerty(PhysicalKey.K, CommandModifier);
        compact = CompactWindow.Current!;
        Settle(compact, waitLonger: true);
        Assert.Equal(edge, compact.Position);
        compact.Close();
        Settle(window);

        SettingsService.RememberCompactPosition(screen.Right - (size.Width * screen.Scaling / 2), screen.Y + 300);
        window.KeyPressQwerty(PhysicalKey.K, CommandModifier);
        compact = CompactWindow.Current!;
        Settle(compact, waitLonger: true);
        var margin = (int)(24 * screen.Scaling);
        Assert.Equal(new PixelPoint(screen.Right - (int)Math.Ceiling(Math.Max(compact.Bounds.Width, 200) * screen.Scaling) - margin, screen.Y + margin), compact.Position);
        Assert.True(MatWindowPlacement.IsVisible(compact.Position.X, compact.Position.Y, compact.Bounds.Width, compact.Bounds.Height, [screen]));
        compact.Close();
        Settle(window);
        Assert.False(CompactWindow.IsOpen);

        // the page Sensoren opens it too; without favourites it says how to get some
        foreach (var favorite in SensorPreferenceService.Favorites(SensorHub.Current.Catalog))
        {
            SensorPreferenceService.SetFavorite(favorite.Key, false);
        }

        window.ShowSensors();
        Settle(window);
        Click(window.SensorsPage.CompactButton);
        compact = CompactWindow.Current!;
        Settle(compact, waitLonger: true);
        Assert.Empty(compact.Items);
        Save(compact, "compact-empty");
        CompactWindow.CloseCurrent();
        window.Close();
    }

    [AvaloniaFact]
    public void The_tray_menu_shows_the_favourites_the_compact_view_and_the_log_and_the_value_icons()
    {
        using var data = new TestData();
        SampleData.Create();
        data.UseDemo(ticks: 3, start: Start);
        using var tray = new TrayIcon(App.Instance);
        var entries = tray.Menu.Build();
        var own = entries.Where(entry => entry.Role == MatTrayRole.Own).Select(entry => entry.Text).ToList();

        // the first six favourites with their value, then the compact view and the log
        var separator = OperatingSystem.IsWindows() ? "\t" : "   ";
        var favorites = SensorPreferenceService.Favorites(SensorHub.Current.Catalog);
        Assert.Equal(TrayIcon.MenuFavorites, own.Count - 2);
        Assert.Equal($"CPU{separator}{SensorFormat.Value(favorites[0], SensorHub.Current.ValueOf(favorites[0].Key)!.Value)}", own[0]);
        Assert.Equal(["Kompaktansicht", "Protokoll starten"], own[^2..]);
        Assert.Equal(
            [MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator, .. Enumerable.Repeat(MatTrayRole.Own, 6),
                MatTrayRole.Separator, MatTrayRole.Own, MatTrayRole.Own, MatTrayRole.Separator, MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator,
                MatTrayRole.Quit],
            entries.Select(entry => entry.Role));

        // "Protokoll starten" starts one, the menu says "stoppen" then
        entries.First(entry => entry.Text == "Protokoll starten").Run?.Invoke();
        WaitFor(null, () => LogService.IsRunning);
        tray.Refresh();
        var stop = tray.Menu.Build().First(entry => entry.Text == "Protokoll stoppen");
        stop.Run?.Invoke();
        WaitFor(null, () => !LogService.IsRunning);

        // "Kompaktansicht" opens it, the menu says "schließen" then
        tray.Menu.Build().First(entry => entry.Text == "Kompaktansicht").Run?.Invoke();
        Assert.True(CompactWindow.IsOpen);
        tray.Refresh();
        Assert.Contains(tray.Menu.Build(), entry => entry.Text == "Kompaktansicht schließen");
        CompactWindow.CloseCurrent();

        // the values as icons: the sensors "im Infobereich", drawn again only when their number changes
        Assert.Empty(tray.ValueIcons.Shown);
        SettingsService.Update(settings => settings with { Tray = new TraySettings { ShowValueIcons = true } });
        tray.Refresh();
        var shown = tray.ValueIcons.Shown;
        Assert.Equal(["demo/cpu/temperature/package", "demo/gpu/temperature/core"], shown.Select(icon => icon.Key));
        Assert.Matches(@"^\d{2}$", shown[0].Text);
        Assert.Matches(@"^CPU: \d+ °C$", shown[0].ToolTip);
        var draws = tray.ValueIcons.Draws;
        tray.Refresh();
        Assert.Equal(draws, tray.ValueIcons.Draws);
        SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Fahrenheit });
        tray.Refresh();
        Assert.Matches(@"^1\d{2}$", tray.ValueIcons.Shown[0].Text);
        Assert.Equal(draws + 2, tray.ValueIcons.Draws);

        // "Anwendung ins Tray minimieren" off: no icon in the tray at all, the value icons go too – and come back with it
        SettingsService.Update(settings => settings with { MinimizeToTray = false });
        tray.Refresh();
        Assert.Empty(tray.ValueIcons.Shown);
        SettingsService.Update(settings => settings with { MinimizeToTray = true });
        tray.Refresh();
        Assert.Equal(2, tray.ValueIcons.Shown.Count);

        SettingsService.Update(settings => settings with { Tray = new TraySettings { ShowValueIcons = false } });
        tray.Refresh();
        Assert.Empty(tray.ValueIcons.Shown);
    }

    [AvaloniaFact]
    public void A_value_icon_holds_a_short_number()
    {
        using var data = new TestData();
        Assert.Equal("54", TrayValueIcon.ShortText(SensorKind.Temperature, 54.4));
        Assert.Equal("4,8", TrayValueIcon.ShortText(SensorKind.Clock, 4812));
        Assert.Equal("1,3k", TrayValueIcon.ShortText(SensorKind.Fan, 1250));
        Assert.Equal("6,5", TrayValueIcon.ShortText(SensorKind.Power, 6.5));
        Assert.Equal("212", TrayValueIcon.ShortText(SensorKind.Power, 212));
        Assert.Equal("12M", TrayValueIcon.ShortText(SensorKind.Throughput, 12.4 * 1024 * 1024));
        Assert.Equal("1,25", TrayValueIcon.ShortText(SensorKind.Voltage, 1.25));
        Assert.Equal("–", TrayValueIcon.ShortText(SensorKind.Load, double.NaN));

        // times, drive sizes and graphics memory in their own short units (not "7,2k" for two hours)
        Assert.Equal("2h", TrayValueIcon.ShortText(SensorKind.TimeSpan, 7200));
        Assert.Equal("1,5h", TrayValueIcon.ShortText(SensorKind.TimeSpan, 5400));
        Assert.Equal("45m", TrayValueIcon.ShortText(SensorKind.TimeSpan, 2700));
        Assert.Equal("30s", TrayValueIcon.ShortText(SensorKind.TimeSpan, 30));
        Assert.Equal("14h", TrayValueIcon.ShortText(SensorKind.TimeSpan, 14 * 3600));
        Assert.Equal("5d", TrayValueIcon.ShortText(SensorKind.TimeSpan, 5 * 86_400));
        Assert.Equal("35T", TrayValueIcon.ShortText(SensorKind.Data, 35_868));
        Assert.Equal("512G", TrayValueIcon.ShortText(SensorKind.Data, 512));
        Assert.Equal("9,6G", TrayValueIcon.ShortText(SensorKind.Data, 9.6));
        Assert.Equal("15G", TrayValueIcon.ShortText(SensorKind.SmallData, 15_258));
        Assert.Equal("980M", TrayValueIcon.ShortText(SensorKind.SmallData, 980));
        SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Fahrenheit });
        Assert.Equal("129", TrayValueIcon.ShortText(SensorKind.Temperature, 54));
        Assert.True(TrayValueIcon.Png("54", 1).Length > 100);
    }
}
