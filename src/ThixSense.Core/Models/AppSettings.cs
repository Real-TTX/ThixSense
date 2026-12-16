namespace ThixSense.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The unit temperatures are shown in (values, thresholds and logs stay in °C).</summary>
public enum TemperatureUnit
{
    Celsius = 0,
    Fahrenheit = 1,
}

/// <summary>The size of the compact view.</summary>
public enum CompactSize
{
    Small = 0,
    Medium = 1,
    Large = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The setting "Sprache": "de", "en" or null = the system (MatDesktop's MatLanguage; takes effect at the next start).</summary>
    public string? Language { get; init; }

    // ---- Sensors ----------------------------------------------------------------------------------------------------

    public TemperatureUnit TemperatureUnit { get; init; } = TemperatureUnit.Celsius;

    /// <summary>How often the sensors are read (250 – 10 000 ms).</summary>
    public int PollingIntervalMs { get; init; } = 1000;

    /// <summary>How far the history of every sensor reaches back (the charts and sparklines; 1 – 120 minutes).</summary>
    public int HistoryMinutes { get; init; } = 10;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no icon in the tray at all (also no value icons), closing the
    /// window ends ThixSense and every start shows the window. On by default: logs and alerts need ThixSense running with the window closed.
    /// </summary>
    public bool MinimizeToTray { get; init; } = true;

    /// <summary>
    /// At the sign-in ThixSense starts in the tray / menu bar without the window ("Im Infobereich starten"). Only with
    /// <see cref="MinimizeToTray"/> on: without the tray every start shows the window.
    /// </summary>
    public bool StartInTray { get; init; } = true;

    /// <summary>The compact view opens when ThixSense starts.</summary>
    public bool OpenCompactAtStart { get; init; }

    public CompactWindowSettings Compact { get; init; } = new();

    public TraySettings Tray { get; init; } = new();

    public LoggingSettings Logging { get; init; } = new();

    /// <summary>How often this computer writes its status to the cloud (0 = never; 1, 5 or 15 minutes).</summary>
    public int ShareStatusMinutes { get; init; } = 5;

    /// <summary>A notification when an alert fires.</summary>
    public bool NotifyAlerts { get; init; } = true;

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1180;

    public double WindowHeight { get; init; } = 820;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>How the sensor table looks on this computer: its folded hardware groups and its density.</summary>
    public SensorTableSettings SensorTable { get; init; } = new();

    /// <summary>The CSV file of each log on this computer (key: the log's id). Paths of this device: never part of the synced record.</summary>
    public IReadOnlyDictionary<string, string> LogFiles { get; init; } = new Dictionary<string, string>();

    public CloudSettings Cloud { get; init; } = new();
}

/// <summary>The window of the compact view on this computer (what it shows is synced: SensorPreferences.Compact).</summary>
public sealed record CompactWindowSettings
{
    public bool AlwaysOnTop { get; init; } = true;

    /// <summary>0.6 – 1.0.</summary>
    public double Opacity { get; init; } = 0.92;

    public CompactSize Size { get; init; } = CompactSize.Medium;

    /// <summary>A sparkline beside every value.</summary>
    public bool ShowGraphs { get; init; } = true;

    /// <summary>The last position on the screen (null: not placed yet, it opens at the top right).</summary>
    public double? X { get; init; }

    public double? Y { get; init; }
}

/// <summary>The sensor table on this computer (remembered by the app, like the size of the window).</summary>
public sealed record SensorTableSettings
{
    /// <summary>The keys of the hardware groups that are folded (keys of this computer).</summary>
    public IReadOnlyList<string> CollapsedHardware { get; init; } = [];

    /// <summary>Tight rows, like the sensor window of HWiNFO ("Kompakt").</summary>
    public bool IsCompact { get; init; }
}

/// <summary>The tray / menu bar.</summary>
public sealed record TraySettings
{
    /// <summary>The values of the sensors "im Infobereich" as their own small icons (Windows) or as text in the menu bar (macOS).</summary>
    public bool ShowValueIcons { get; init; }
}

/// <summary>How logs are written.</summary>
public sealed record LoggingSettings
{
    /// <summary>Where the CSV files go (empty: the folder "sensor-logs" in the data folder).</summary>
    public string Folder { get; init; } = "";

    /// <summary>The interval of a new log (250 – 60 000 ms).</summary>
    public int IntervalMs { get; init; } = 2000;

    /// <summary>"54,3" instead of "54.3" in the CSV (German Excel reads it as numbers).</summary>
    public bool DecimalComma { get; init; } = true;

    /// <summary>A log ends cleanly when its file reaches this size (10 – 4 000 MB).</summary>
    public int MaxFileMegabytes { get; init; } = 200;

    /// <summary>A log starts with ThixSense.</summary>
    public bool StartAtLaunch { get; init; }
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
