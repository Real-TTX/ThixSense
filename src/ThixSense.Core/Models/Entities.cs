using System.Text.Json.Serialization;

namespace ThixSense.Core.Models;

/// <summary>Whether a row still has to go to the cloud.</summary>
public enum SyncState
{
    Synced = 0,
    Pending = 1,

    /// <summary>The cloud refused it (too large, or the kind never goes there): it stays on this computer only.</summary>
    LocalOnly = 2,
}

/// <summary>
/// Everything ThixSense keeps of its own (alerts, logs, computers, sensor preferences): one row in the store (SenseStore) and one item in the
/// general sync of MatCloud (app "sense"). The JSON of a record is what the store keeps and what the cloud gets; <see cref="SyncState"/> is local
/// only. No path and no secret of this computer is ever part of a record.
/// </summary>
public abstract record SenseEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The last change (the cloud: the last writer wins by this).</summary>
    public DateTimeOffset UpdateDate { get; init; }

    [JsonIgnore]
    public SyncState SyncState { get; init; }
}

/// <summary>When an alert fires: the value is above or below the threshold.</summary>
public enum AlertComparison
{
    Above,
    Below,
}

/// <summary>
/// A rule that notifies: when its sensor stays above (or below) the threshold for <see cref="DurationSeconds"/>, it fires; it rearms after the value
/// was back for <see cref="DurationSeconds"/> and not before <see cref="CooldownMinutes"/>. The sensor is a key of one computer
/// (<see cref="SensorKey"/>) or a role that every computer knows (<see cref="Role"/>, <see cref="SensorKey"/> empty). Synced (collection "alerts").
/// </summary>
public sealed record AlertRule : SenseEntity
{
    public string Name { get; init; } = "";

    /// <summary>The sensor of one computer ("/amdcpu/0/temperature/2"); empty: the sensor with <see cref="Role"/> on every computer.</summary>
    public string SensorKey { get; init; } = "";

    /// <summary>The role of the sensor (also set for a sensor key, when that sensor has one).</summary>
    public SensorRole Role { get; init; }

    /// <summary>The name of the sensor when the rule was made ("CPU (Tctl/Tdie)"): shown on a computer that does not have it.</summary>
    public string SensorName { get; init; } = "";

    /// <summary>The kind of the sensor (the unit of <see cref="Threshold"/>).</summary>
    public SensorKind Kind { get; init; }

    /// <summary>The computer the rule is for (null: every computer of the account).</summary>
    public Guid? ComputerId { get; init; }

    public AlertComparison Comparison { get; init; }

    /// <summary>The threshold in the base unit of <see cref="Kind"/> (°C, %, W …).</summary>
    public double Threshold { get; init; }

    /// <summary>How long the value must stay beyond the threshold before the rule fires (0 = at once).</summary>
    public int DurationSeconds { get; init; } = 10;

    /// <summary>The least time between two notifications of this rule.</summary>
    public int CooldownMinutes { get; init; } = 15;

    /// <summary>Show a notification when it fires.</summary>
    public bool Notify { get; init; } = true;

    /// <summary>Start a log when it fires (unless one runs).</summary>
    public bool StartLog { get; init; }

    public bool IsEnabled { get; init; } = true;
}

/// <summary>What the alert form sends (the business layer checks it).</summary>
public sealed record AlertInput
{
    public string Name { get; init; } = "";

    public string SensorKey { get; init; } = "";

    public SensorRole Role { get; init; }

    public string SensorName { get; init; } = "";

    public SensorKind Kind { get; init; }

    public Guid? ComputerId { get; init; }

    public AlertComparison Comparison { get; init; }

    /// <summary>The threshold in the base unit (the form converts °F with SensorFormat.ToBase).</summary>
    public double Threshold { get; init; }

    public int DurationSeconds { get; init; } = 10;

    public int CooldownMinutes { get; init; } = 15;

    public bool Notify { get; init; } = true;

    public bool StartLog { get; init; }

    public bool IsEnabled { get; init; } = true;
}

/// <summary>One sensor of a log with its statistics over the whole log (base unit of <see cref="Kind"/>).</summary>
public sealed record LoggedSensor(string Key, string Name, string Hardware, SensorKind Kind, double Minimum, double Maximum, double Average);

/// <summary>
/// A log: the values of the chosen sensors at an interval into a CSV file on the logging computer, with its statistics. Synced (collection "logs"):
/// every device sees the log and its statistics, and its samples too when they are small (<see cref="Samples"/>); the file itself stays on the
/// computer that wrote it (<see cref="FileName"/> is a path of this computer, kept apart from the record).
/// </summary>
public sealed record LogSession : SenseEntity
{
    public string Name { get; init; } = "";

    public string Note { get; init; } = "";

    /// <summary>The computer that logged (ComputerService.ThisComputerId there).</summary>
    public Guid ComputerId { get; init; }

    public string ComputerName { get; init; } = "";

    public DateTimeOffset Start { get; init; }

    /// <summary>Null: the log still runs (or ended without a stop: the app was ended hard).</summary>
    public DateTimeOffset? End { get; init; }

    public int IntervalMs { get; init; }

    public long SampleCount { get; init; }

    public IReadOnlyList<LoggedSensor> Sensors { get; init; } = [];

    /// <summary>The CSV file on this computer (empty on every other device; never in the synced record).</summary>
    [JsonIgnore]
    public string FileName { get; init; } = "";

    /// <summary>The CSV gzip-packed and base64 when it is small enough for the cloud (packed up to LogService.MaxSyncedSampleBytes and only while the whole record fits SyncContract.MaxDataLength), else null: "nur auf &lt;Computer&gt;".</summary>
    public string? Samples { get; init; }

    /// <summary>Has no end yet: it runs (LogService.Current) or the app was ended before it could stop it.</summary>
    [JsonIgnore]
    public bool IsOpen => End is null;

    /// <summary>From start to end (zero while it is open).</summary>
    [JsonIgnore]
    public TimeSpan Duration => (End ?? Start) - Start;
}

/// <summary>
/// A computer of the account with its last status: name, system, its summary, the values of the roles, when it was last seen and its version of
/// ThixSense. Written only by that computer, every few minutes while it is connected (ComputerService). Key = the computer id. Synced (collection
/// "computers").
/// </summary>
public sealed record ComputerEntry : SenseEntity
{
    public string Name { get; init; } = "";

    /// <summary>"Windows 11 Pro 24H2", "macOS 15.5".</summary>
    public string Os { get; init; } = "";

    public string Model { get; init; } = "";

    public string Cpu { get; init; } = "";

    public string Gpu { get; init; } = "";

    public double MemoryGb { get; init; }

    public SystemSummary Summary { get; init; } = SystemSummary.Empty;

    /// <summary>The value of each role this computer has (base units).</summary>
    public IReadOnlyDictionary<SensorRole, SensorValue> Values { get; init; } = new Dictionary<SensorRole, SensorValue>();

    public DateTimeOffset LastSeen { get; init; }

    public string AppVersion { get; init; } = "";
}

/// <summary>What one sensor looks like on this computer: an own name, hidden, a favourite (compact view and overview) and in the tray.</summary>
public sealed record SensorPreference
{
    /// <summary>The own name (empty: the name of the source).</summary>
    public string CustomName { get; init; } = "";

    public bool IsHidden { get; init; }

    public bool IsFavorite { get; init; }

    /// <summary>The place among the favourites (0 = first).</summary>
    public int FavoriteOrder { get; init; }

    /// <summary>The value in the tray / menu bar (at most four sensors).</summary>
    public bool ShowInTray { get; init; }

    [JsonIgnore]
    public bool IsDefault => CustomName.Length == 0 && !IsHidden && !IsFavorite && !ShowInTray;
}

/// <summary>What the compact view shows (the window itself – position, size, opacity – is a setting of this computer: AppSettings.Compact).</summary>
public sealed record CompactOptions
{
    /// <summary>Minimum and maximum beside the value.</summary>
    public bool ShowMinMax { get; init; }

    /// <summary>The hardware above each sensor ("AMD Ryzen 9 7950X").</summary>
    public bool ShowHardwareName { get; init; }

    /// <summary>1 to 3 columns of sensors.</summary>
    public int Columns { get; init; } = 1;
}

/// <summary>
/// The sensor preferences of one computer (key = the computer id): per sensor key its <see cref="SensorPreference"/>, and the options of the
/// compact view. Synced (collection "preferences"), so they come back after a new installation; written only by that computer.
/// </summary>
public sealed record SensorPreferences : SenseEntity
{
    public IReadOnlyDictionary<string, SensorPreference> Sensors { get; init; } = new Dictionary<string, SensorPreference>();

    public CompactOptions Compact { get; init; } = new();
}
