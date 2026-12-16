using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Platform;
using ThixSense.Pages;

namespace ThixSense;

/// <summary>
/// The main window: Übersicht, Sensoren, System, Protokolle, Warnungen, Geräte, the settings and About in one window (DESK-03/04). The middle of
/// the title bar shows the running log with its time, or the state of the sensor source; at its right the button of the compact view. Closing
/// the window only hides it: ThixSense keeps running in the tray / menu bar (the sensors are read on, a log goes on, alerts notify) – with
/// "Anwendung ins Tray minimieren" off it ends (CloseToTrayOrExit). Keys:
/// Ctrl/Cmd+1 … 6 the sections, +, settings, +B fold the menu, +K the compact view, F5 refresh. ShowSensor, ShowLog, ShowAlert and
/// ShowNewAlert open an item from anywhere (the overview, the tray, a notification).
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly Lazy<OverviewPage> _overview = new(() => new OverviewPage());
    private readonly Lazy<SensorsPage> _sensors = new(() => new SensorsPage());
    private readonly Lazy<SystemPage> _system = new(() => new SystemPage());
    private readonly Lazy<LogsPage> _logs = new(() => new LogsPage());
    private readonly Lazy<AlertsPage> _alerts = new(() => new AlertsPage());
    private readonly Lazy<DevicesPage> _devices = new(() => new DevicesPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly MatNavItem _navOverview;
    private readonly MatNavItem _navSensors;
    private readonly MatNavItem _navSystem;
    private readonly MatNavItem _navLogs;
    private readonly MatNavItem _navAlerts;
    private readonly MatNavItem _navDevices;
    private readonly MatNavItem _navSettings;
    private int _statusPosted;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        // where it was; outside the screens connected now centred in its default size, maximised again on its screen (MatDesktop)
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        var command = Ui.CommandKey.Name;
        _navOverview = new MatNavItem("dashboard", T("Übersicht", "Overview"), $"{command}+1");
        _navSensors = new MatNavItem("activity", T("Sensoren", "Sensors"), $"{command}+2");
        _navSystem = new MatNavItem("info", "System", $"{command}+3");
        _navLogs = new MatNavItem("file-text", T("Protokolle", "Logs"), $"{command}+4");
        _navAlerts = new MatNavItem("bell", T("Warnungen", "Alerts"), $"{command}+5");
        _navDevices = new MatNavItem("monitor", T("Geräte", "Devices"), $"{command}+6");
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.Items.AddRange([_navOverview, _navSensors, _navSystem, _navLogs, _navAlerts, _navDevices]);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();

        CompactButton.Click += (_, _) => Compact.CompactWindow.Toggle();
        Compact.CompactWindow.OpenChanged += (_, _) => Ui.Post(RefreshCompactButton);
        RefreshCompactButton();
        StatusButton.Click += (_, _) =>
        {
            if (LogService.IsRunning)
            {
                ShowLogs();
            }
            else
            {
                ShowSensors();
            }
        };
        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        SettingsService.Changed += (_, _) => Ui.Post(RefreshCloudStatus);
        SensorHub.Updated += (_, _) => PostStatus();
        LogService.RunningChanged += (_, _) => PostStatus();
        ApplySidebar();
        RefreshStatus();
        ShowOverview();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>When the window was last typed or clicked in (a full auto update waits while it is in use).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.MinValue;

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock CloudText { get; private set; } = null!;

    /// <summary>The words in the middle of the title bar (tests).</summary>
    public string StatusLine => StatusText.Text ?? "";

    public OverviewPage OverviewPage => _overview.Value;

    public SensorsPage SensorsPage => _sensors.Value;

    public SystemPage SystemPage => _system.Value;

    public LogsPage LogsPage => _logs.Value;

    public AlertsPage AlertsPage => _alerts.Value;

    public DevicesPage DevicesPage => _devices.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        var wasHidden = !IsVisible;
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (wasHidden && PageHost.Content is ISensePage page)
        {
            page.Refresh();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    public void ShowOverview() => Select(_navOverview, _overview.Value);

    /// <summary>Sensoren; filtered to the favourites or to one piece of hardware (the overview's links) when asked.</summary>
    public void ShowSensors(bool onlyFavorites = false, string? hardwareKey = null)
    {
        Select(_navSensors, _sensors.Value);
        if (onlyFavorites || hardwareKey is not null)
        {
            _sensors.Value.Filter(onlyFavorites, hardwareKey);
        }
        else if (_sensors.Value.IsDetailShown)
        {
            _sensors.Value.ShowList();
        }
    }

    /// <summary>The detail of a sensor (a favourite, the tray, the compact view); <paramref name="tab"/> chooses its tab.</summary>
    public void ShowSensor(string key, string? tab = null)
    {
        Select(_navSensors, _sensors.Value);
        _sensors.Value.ShowDetail(key, tab);
    }

    public void ShowSystem() => Select(_navSystem, _system.Value);

    public void ShowLogs() => Select(_navLogs, _logs.Value);

    /// <summary>The detail of a log (the notification "gespeichert", the sensors' message).</summary>
    public void ShowLog(Guid id)
    {
        Select(_navLogs, _logs.Value);
        _logs.Value.ShowLog(id);
    }

    public void ShowAlerts() => Select(_navAlerts, _alerts.Value);

    /// <summary>The form of a new alert, for a sensor of this computer when given ("Warnung anlegen").</summary>
    public void ShowNewAlert(string? sensorKey = null)
    {
        Select(_navAlerts, _alerts.Value);
        _alerts.Value.ShowNew(sensorKey);
    }

    /// <summary>The form of an alert.</summary>
    public void ShowAlert(Guid id)
    {
        Select(_navAlerts, _alerts.Value);
        _alerts.Value.ShowEdit(id);
    }

    public void ShowDevices() => Select(_navDevices, _devices.Value);

    public void ShowSettings(string? tab = null)
    {
        Select(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout()
    {
        Sidebar.Select(null);
        PageHost.Content = _about.Value;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixSense keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off: then it
        // ends (the same clean end as "Beenden").
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixSense ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixSense ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    /// <summary>
    /// Whether a close only hides the window: the window's own close (the X, Alt+F4, Cmd+W) while ThixSense keeps running. When the application or
    /// the system ends (Beenden, the macOS menu or Dock, sign-out, shutdown) the window closes – refusing would cancel the system's request.
    /// </summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined;

    private void Select(MatNavItem item, Control page)
    {
        Sidebar.Select(item);
        PageHost.Content = page;
        if (page is ISensePage sensePage)
        {
            sensePage.Refresh();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (e.Key == Key.F5 && PageHost.Content is ISensePage page)
        {
            e.Handled = true;
            page.Refresh();
            return;
        }

        if (!e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            return;
        }

        Action? show = e.Key switch
        {
            Key.D1 => ShowOverview,
            Key.D2 => () => ShowSensors(),
            Key.D3 => ShowSystem,
            Key.D4 => ShowLogs,
            Key.D5 => ShowAlerts,
            Key.D6 => ShowDevices,
            Key.OemComma => () => ShowSettings(),
            Key.B when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ToggleSidebar,
            Key.K => Compact.CompactWindow.Toggle,
            _ => null,
        };
        if (show is not null)
        {
            e.Handled = true;
            show();
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        Action show = item == _navSettings ? () => ShowSettings()
            : item == _navSensors ? () => ShowSensors()
            : item == _navSystem ? ShowSystem
            : item == _navLogs ? ShowLogs
            : item == _navAlerts ? ShowAlerts
            : item == _navDevices ? ShowDevices
            : ShowOverview;
        show();
    }

    // ---- The middle of the title bar ------------------------------------------------------------------------------------

    /// <summary>A tick of the hub or a log started / stopped (any thread): the status follows, once for many changes in a row.</summary>
    private void PostStatus()
    {
        if (Interlocked.Exchange(ref _statusPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _statusPosted, 0);
            RefreshStatus();
        });
    }

    /// <summary>The running log with its time, else the state of the sensor source.</summary>
    private void RefreshStatus()
    {
        if (LogService.Current is { } log)
        {
            StatusIcon.Icon = "file-text";
            StatusIcon.Use(MatIcon.ForegroundProperty, "Mat.DangerText");
            StatusText.Text = F("Protokoll läuft · {0}", "Log running · {0}", ElapsedText(AppClock.UtcNow - log.Start));
            ToolTip.SetTip(StatusButton, $"{log.Name} – {Texts.Count((int)log.SampleCount, T("Messung", "sample"), T("Messungen", "samples"))}");
        }
        else
        {
            var snapshot = SensorHub.Current;
            var status = snapshot.Status;
            var hasSensors = snapshot.Catalog.Sensors.Count > 0;
            StatusIcon.Icon = status.State == SourceState.Unavailable && !hasSensors ? "alert" : "activity";
            StatusIcon.Use(MatIcon.ForegroundProperty, status.State == SourceState.Full ? "Mat.TextMuted" : "Mat.WarningText");
            StatusText.Text = hasSensors ? $"{Texts.Count(snapshot.Catalog.Sensors.Count, T("Sensor", "sensor"), T("Sensoren", "sensors"))} · {status.SourceName}" : status.Message;
            ToolTip.SetTip(StatusButton, status.Hint is { Length: > 0 } hint ? $"{status.Message}\n{hint}" : status.Message);
        }

        AutomationProperties.SetName(StatusButton, StatusText.Text);
    }

    /// <summary>How long the log runs: "03:12", "1:02:05", "26:00:00" – the hours go on past a day (a log may run for days).</summary>
    internal static string ElapsedText(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1 ? $@"{(int)elapsed.TotalHours}:{elapsed:mm\:ss}" : elapsed.ToString(@"mm\:ss");

    /// <summary>The button of the compact view says whether it opens or closes it.</summary>
    private void RefreshCompactButton()
    {
        var open = Compact.CompactWindow.IsOpen;
        CompactLabel.Text = open ? T("Kompaktansicht schließen", "Close compact view") : T("Kompaktansicht", "Compact view");
        ToolTip.SetTip(CompactButton, $"{(open ? T("Kompaktansicht schließen", "Close compact view") : T("Kompaktansicht öffnen – ein kleines Fenster mit deinen Favoriten, immer im Vordergrund", "Open compact view – a small window with your favorites, always on top"))} ({Ui.CommandKey.Name}+K)");
        AutomationProperties.SetName(CompactButton, CompactLabel.Text);
    }

    /// <summary>The button of the compact view in the title bar (tests).</summary>
    public Button CompactViewButton => CompactButton;

    // ---- The foot of the menu ---------------------------------------------------------------------------------------------

    /// <summary>The cloud state at the foot of the menu (above the version); a waiting update is MatNav's own link.</summary>
    private void AddToMenuFoot()
    {
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 10), Children = { CloudStatus } };
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Synchronisiert · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Synchronisiere …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("Cloud nicht erreichbar", "Cloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("Cloud verbunden", "Cloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1})", "{0} (last {1})", status.Message, last.ToString("T", Culture)) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

/// <summary>A page of the window: shown again (switching to it, F5, back from the tray) it reads what it shows anew.</summary>
public interface ISensePage
{
    void Refresh();
}
