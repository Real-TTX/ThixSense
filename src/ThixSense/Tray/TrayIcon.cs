using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MatDesktop;
using ThixSense.Compact;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixSense 1.0.0", the state in words, "ThixSense öffnen", then ThixSense's own items: the values of the favourites (the first
/// six; a click opens the sensor), "Kompaktansicht", "Protokoll starten" / "stoppen" –, "Einstellungen …", "Log-Ordner öffnen", "Update
/// installieren …" while one waits, "Beenden". The tooltip tells the source and a running log. With TraySettings.ShowValueIcons the sensors
/// "im Infobereich" stand beside it as icons of their own (<see cref="TrayValueIcons"/>). Menu and value icons follow once a second. With
/// "Anwendung ins Tray minimieren" off none of them shows (TrayBehavior); the object stays for the notifications.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    /// <summary>How many favourites the menu shows.</summary>
    public const int MenuFavorites = 6;

    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private readonly TrayValueIcons _valueIcons;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _updateAvailable;
    private int _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _ = _app.RequestExitAsync())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(ReportService.EnsureDiagnosticFolder()),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        _valueIcons = new TrayValueIcons(app, key => _app.ShowMainWindow(window => window.ShowSensor(key)));
        LogService.RunningChanged += OnLogChanged;
        CompactWindow.OpenChanged += OnCompactChanged;
        _timer.Tick += (_, _) => OnTimer();
        _timer.Start();
        _valueIcons.Update(ShowsValueIcons);
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The value icons beside the app's icon.</summary>
    public TrayValueIcons ValueIcons => _valueIcons;

    /// <summary>
    /// Whether the value icons are shown: "Werte als Symbole" on – and "Anwendung ins Tray minimieren" on, without it there is no icon in the
    /// tray at all (TrayBehavior).
    /// </summary>
    public static bool ShowsValueIcons => SettingsService.Get() is { Tray.ShowValueIcons: true, MinimizeToTray: true };

    /// <summary>The state of the tray: no sensor at all waits (amber), else running (green).</summary>
    public static MatState State => SensorHub.Current is { Status.State: SourceState.Unavailable, Catalog.Sensors.Count: 0 } && SensorHub.IsRunning
        ? MatState.Waiting
        : MatState.Running;

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixSense/Assets/tray-macos.png" : "avares://ThixSense/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixSense's own (TRAY-04: an alert fired, also with the window closed); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    /// <summary>Menu, tooltip and value icons as they are now (once a second, and after a change).</summary>
    public void Refresh()
    {
        Update();
        _tray.Refresh();
        _valueIcons.Update(ShowsValueIcons);
    }

    /// <summary>
    /// Once a second: the value icons; on Windows also the menu (it shows what the last refresh gave it). macOS asks for the menu when it opens
    /// (MenuOpening), so there it is not built again every second while it may be open.
    /// </summary>
    private void OnTimer()
    {
        if (OperatingSystem.IsMacOS())
        {
            _valueIcons.Update(ShowsValueIcons);
            return;
        }

        Refresh();
    }

    public void Dispose()
    {
        _timer.Stop();
        LogService.RunningChanged -= OnLogChanged;
        CompactWindow.OpenChanged -= OnCompactChanged;
        _valueIcons.Dispose();
        _tray.Dispose();
    }

    private void OnLogChanged(object? sender, LogSession? log) => PostRefresh();

    private void OnCompactChanged(object? sender, EventArgs e) => PostRefresh();

    /// <summary>Something changed (any thread): the menu and the icon follow, once for many changes in a row.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
            Refresh();
        });
    }

    /// <summary>The model: the state, the tooltip, the favourites with their values, the compact view, the log and whether an update waits.</summary>
    private void Update()
    {
        _menu.State = State;
        var snapshot = SensorHub.Current;
        _menu.TooltipText = LogService.Current is { } log ? F("Protokoll läuft: {0}", "Log running: {0}", log.Name) : snapshot.Status.Message;
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        var separator = OperatingSystem.IsWindows() ? "\t" : "   ";
        foreach (var sensor in SensorPreferenceService.Favorites(snapshot.Catalog).Take(MenuFavorites))
        {
            var key = sensor.Key;
            var value = snapshot.ValueOf(key) is { } number ? SensorFormat.Value(sensor, number) : "–";
            _menu.AddOwn($"{SensorPreferenceService.DisplayName(sensor)}{separator}{value}", () => _app.ShowMainWindow(window => window.ShowSensor(key)));
        }

        _menu.AddOwnSeparator();
        _menu.AddOwn(CompactWindow.IsOpen ? T("Kompaktansicht schließen", "Close compact view") : T("Kompaktansicht", "Compact view"), CompactWindow.Toggle);
        _menu.AddOwn(LogService.IsRunning ? T("Protokoll stoppen", "Stop log") : T("Protokoll starten", "Start log"), ToggleLog, enabled: LogService.IsRunning || !AccessPolicy.IsLoggingDisabled);
    }

    /// <summary>
    /// "Protokoll starten" (all sensors that are not hidden, the settings' interval) or "stoppen" – the file work off the UI thread; an error as a
    /// notification. (async void: a menu item runs an Action; anything unexpected goes to the app's handler of unhandled errors.)
    /// </summary>
    private async void ToggleLog()
    {
        try
        {
            if (LogService.IsRunning)
            {
                if (await LogActions.StopAsync() is { } stopped)
                {
                    var id = stopped.Id;
                    ShowNotification(T("Protokoll gespeichert", "Log saved"),
                        F("„{0}“ – {1}.", "“{0}” – {1}.", stopped.Name, Texts.Count((int)stopped.SampleCount, T("Messung", "sample"), T("Messungen", "samples"))),
                        navigate: window => window.ShowLog(id));
                }
            }
            else
            {
                await LogActions.StartAsync();
            }
        }
        catch (BusinessException exception)
        {
            ShowNotification(T("Protokoll", "Log"), exception.Message, isWarning: true);
        }

        Refresh();
    }
}
