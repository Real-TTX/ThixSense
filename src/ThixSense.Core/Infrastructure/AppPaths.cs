namespace ThixSense.Core.Infrastructure;

/// <summary>
/// Where ThixSense keeps its files. Program files and user data are separate: updates and uninstalling never touch the
/// user data unless the user decides so. The alerts, logs, computers and sensor preferences live in sense.db.
///   Windows: %LocalAppData%\ThixSense (database, settings, updates, logs, temporary files)
///   macOS:   ~/Library/Application Support/ThixSense
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point ThixSense to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "THIXSENSE_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>Alerts, logs, computers, sensor preferences (SQLite).</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "sense.db");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    /// <summary>The diagnostic log of the program (ThixSense.log, problem reports) – not the sensor logs.</summary>
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Where the CSV files of the sensor logs go unless the setting names another folder.</summary>
    public static string DefaultSensorLogDirectory => Path.Combine(DataDirectory, "sensor-logs");

    /// <summary>Temporary files (the elevated jobs of the sensor service).</summary>
    public static string TempDirectory => Path.Combine(DataDirectory, "temp");

    /// <summary>True when a developer or a test pointed ThixSense to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
