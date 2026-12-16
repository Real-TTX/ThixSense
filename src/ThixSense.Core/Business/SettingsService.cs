using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, hub interval, tray) what is new.
/// </summary>
public static class SettingsService
{
    public const int MinPollingIntervalMs = 250;
    public const int MaxPollingIntervalMs = 10_000;
    public const int MinHistoryMinutes = 1;
    public const int MaxHistoryMinutes = 120;
    public const int MinLogIntervalMs = 250;
    public const int MaxLogIntervalMs = 60_000;
    public const int MinLogFileMegabytes = 10;
    public const int MaxLogFileMegabytes = 4_000;
    public const double MinCompactOpacity = 0.6;

    /// <summary>The choices of "Status teilen" (minutes; 0 = aus).</summary>
    public static IReadOnlyList<int> ShareStatusChoices { get; } = [0, 1, 5, 15];

    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>Changes general settings (not the cloud connection: <see cref="SyncService"/>; not the log files: <see cref="LogService"/>).</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var changed = change(current);
        var next = changed with
        {
            Cloud = current.Cloud,
            LogFiles = current.LogFiles,
            Compact = changed.Compact with { X = current.Compact.X, Y = current.Compact.Y },
        };
        Validate(next);
        return Save(_ => next);
    }

    /// <summary>The modes of the main window that are remembered (MatDesktop's MatWindowMode): never minimised.</summary>
    private static readonly HashSet<string> WindowModes = new(StringComparer.Ordinal) { "Normal", "Maximized", "FullScreen" };

    /// <summary>Things the app remembers by itself (window place, size and mode, menu): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            WindowX = next.WindowX,
            WindowY = next.WindowY,
            WindowMode = WindowModes.Contains(next.WindowMode) ? next.WindowMode : "Normal",
            IsSidebarCollapsed = next.IsSidebarCollapsed,
        });
    }

    /// <summary>Where the compact view was moved to (no configuration lock: the app remembers it by itself).</summary>
    public static AppSettings RememberCompactPosition(double x, double y) =>
        Save(settings => settings with { Compact = settings.Compact with { X = x, Y = y } });

    /// <summary>The folded groups and the density of the sensor table (no configuration lock: the app remembers them by itself).</summary>
    public static AppSettings RememberSensorTable(Func<SensorTableSettings, SensorTableSettings> change) =>
        Save(settings => settings with
        {
            SensorTable = change(settings.SensorTable) is { } table
                ? table with { CollapsedHardware = table.CollapsedHardware.Where(key => key.Length > 0).Distinct().ToList() }
                : settings.SensorTable,
        });

    /// <summary>The folder of the sensor logs (the setting, or "sensor-logs" in the data folder).</summary>
    public static string SensorLogFolder()
    {
        var folder = Get().Logging.Folder;
        return folder.Length > 0 ? folder : AppPaths.DefaultSensorLogDirectory;
    }

    /// <summary>The cloud part (only <see cref="SyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    /// <summary>The CSV files of the logs on this device (only <see cref="LogService"/>): no configuration lock.</summary>
    internal static AppSettings UpdateLogFiles(Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> change) =>
        Save(settings => settings with { LogFiles = change(settings.LogFiles) });

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.TemperatureUnit) || !Enum.IsDefined(settings.Compact.Size))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."));
        }

        if (settings.PollingIntervalMs is < MinPollingIntervalMs or > MaxPollingIntervalMs)
        {
            throw new BusinessException(F("Das Abfrageintervall muss zwischen {0} ms und {1} s liegen.", "The polling interval must be between {0} ms and {1} s.",
                    MinPollingIntervalMs, MaxPollingIntervalMs / 1000),
                nameof(AppSettings.PollingIntervalMs));
        }

        if (settings.HistoryMinutes is < MinHistoryMinutes or > MaxHistoryMinutes)
        {
            throw new BusinessException(F("Der Verlauf muss zwischen {0} und {1} Minuten lang sein.", "The history must be between {0} and {1} minutes long.",
                MinHistoryMinutes, MaxHistoryMinutes), nameof(AppSettings.HistoryMinutes));
        }

        if (settings.Compact.Opacity is < MinCompactOpacity or > 1)
        {
            throw new BusinessException(T("Die Deckkraft muss zwischen 60 % und 100 % liegen.", "The opacity must be between 60 % and 100 %."), "CompactOpacity");
        }

        if (!ShareStatusChoices.Contains(settings.ShareStatusMinutes))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."), nameof(AppSettings.ShareStatusMinutes));
        }

        ValidateLogging(settings.Logging);
    }

    private static void ValidateLogging(LoggingSettings logging)
    {
        if (logging.Folder.Length > 0 && !Path.IsPathFullyQualified(logging.Folder))
        {
            throw new BusinessException(T("Bitte einen vollständigen Ordnerpfad angeben.", "Please enter a full folder path."), "LogFolder");
        }

        if (logging.IntervalMs is < MinLogIntervalMs or > MaxLogIntervalMs)
        {
            throw new BusinessException(F("Das Intervall eines Protokolls muss zwischen {0} ms und {1} s liegen.", "The interval of a log must be between {0} ms and {1} s.",
                MinLogIntervalMs, MaxLogIntervalMs / 1000), "LogIntervalMs");
        }

        if (logging.MaxFileMegabytes is < MinLogFileMegabytes or > MaxLogFileMegabytes)
        {
            throw new BusinessException(F("Das Größenlimit muss zwischen {0} MB und {1} MB liegen.", "The size limit must be between {0} MB and {1} MB.",
                MinLogFileMegabytes, MaxLogFileMegabytes), "LogMaxFileMegabytes");
        }
    }
}
