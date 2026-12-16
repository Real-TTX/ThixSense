namespace ThixSense.Core.Models;

/// <summary>What a piece of hardware is (the groups of the sensor table, the tiles of the overview).</summary>
public enum HardwareKind
{
    System,
    Cpu,
    Gpu,
    Memory,
    Motherboard,
    Controller,
    Storage,
    Network,
    Battery,
    Cooler,
    PowerSupply,
}

/// <summary>
/// What a sensor measures. Every value is kept in the base unit of its kind (<see cref="SensorUnits.BaseUnit"/>): °C, %, MHz, W, V, A, RPM,
/// L/h, % (control), % (level), GB (data), MB (small data), B/s, mWh, Hz, × (factor), s, % (humidity), dBA. The business layer converts for
/// the screen (°F, MB/s …); stored values, thresholds and logs stay in the base unit.
/// </summary>
public enum SensorKind
{
    Temperature,
    Load,
    Clock,
    Power,
    Voltage,
    Current,
    Fan,
    Flow,
    Control,
    Level,
    Data,
    SmallData,
    Throughput,
    Energy,
    Frequency,
    Factor,
    TimeSpan,
    Humidity,
    Noise,
}

/// <summary>
/// The few sensors that mean the same on every computer (the first CPU package temperature is <see cref="CpuTemperature"/>, the total CPU load
/// <see cref="CpuLoad"/> …). Alerts, the tiles of the overview and the status of a computer in the cloud use roles, so they work on every computer.
/// At most one sensor of a catalog has a role (except <see cref="None"/>).
/// </summary>
public enum SensorRole
{
    None,
    CpuTemperature,
    CpuLoad,
    CpuPower,
    CpuClock,
    GpuTemperature,
    GpuLoad,
    GpuPower,
    GpuMemoryLoad,
    MemoryLoad,
    MemoryUsed,
    DriveTemperature,
    DriveActivity,
    NetworkDownload,
    NetworkUpload,
    BatteryCharge,
    BatteryPower,
    FanSpeed,
    SystemPower,
    MotherboardTemperature,
}

/// <summary>
/// One piece of hardware: the processor, a graphics card, the mainboard, a controller on it (<see cref="ParentKey"/> = the mainboard), a drive …
/// The key is stable on this computer (LibreHardwareMonitor's identifier "/amdcpu/0" on Windows, "smc", "mach/cpu" … on macOS, "demo/…").
/// </summary>
public sealed record HardwareInfo(string Key, string Name, HardwareKind Kind, string? ParentKey = null);

/// <summary>
/// One sensor of a piece of hardware. <see cref="Key"/> is stable on this computer ("/amdcpu/0/temperature/2", "smc/TC0P", "demo/cpu/temperature/0");
/// preferences, alerts and logs refer to it. <see cref="Order"/> sorts the sensors of one hardware (the source's order).
/// </summary>
public sealed record SensorInfo(string Key, string HardwareKey, string Name, SensorKind Kind, SensorRole Role = SensorRole.None, int Order = 0);

/// <summary>
/// Every hardware and sensor a source found. <see cref="Version"/> grows whenever the source discovered again (hardware plugged in or out): the
/// same reference stays between ticks as long as nothing changed.
/// </summary>
public sealed record SensorCatalog(IReadOnlyList<HardwareInfo> Hardware, IReadOnlyList<SensorInfo> Sensors, long Version)
{
    public static SensorCatalog Empty { get; } = new([], [], 0);

    /// <summary>The sensor of that key (null: not in this catalog).</summary>
    public SensorInfo? Find(string key) => Sensors.FirstOrDefault(sensor => sensor.Key == key);

    /// <summary>The sensor that has the role (null: this computer has none).</summary>
    public SensorInfo? FindRole(SensorRole role) =>
        role == SensorRole.None ? null : Sensors.FirstOrDefault(sensor => sensor.Role == role);

    /// <summary>The hardware of that key (null: not in this catalog).</summary>
    public HardwareInfo? FindHardware(string key) => Hardware.FirstOrDefault(hardware => hardware.Key == key);

    /// <summary>The sensors of one hardware in their order.</summary>
    public IReadOnlyList<SensorInfo> SensorsOf(string hardwareKey) =>
        Sensors.Where(sensor => sensor.HardwareKey == hardwareKey).OrderBy(sensor => sensor.Order).ToList();
}

/// <summary>
/// The statistics of one sensor since the start (or the last reset): the current value, the lowest, the highest, the average and how many values
/// went into it. All in the base unit of the sensor's kind. <see cref="Current"/> is NaN when the sensor gave no value in the last tick (the
/// source left it out, or the source failed): minimum, maximum and average stay.
/// </summary>
public readonly record struct SensorStats(double Current, double Minimum, double Maximum, double Average, long Count)
{
    /// <summary>No value since the start or the last reset: every figure NaN, count 0.</summary>
    public static SensorStats None { get; } = new(double.NaN, double.NaN, double.NaN, double.NaN, 0);

    /// <summary>Whether the sensor gave a value in the last tick (else <see cref="Current"/> is NaN).</summary>
    public bool HasCurrent => double.IsFinite(Current);

    /// <summary>The statistics of a first value.</summary>
    public static SensorStats First(double value) => new(value, value, value, value, 1);

    /// <summary>The statistics with one more value (a running average, no list of values kept).</summary>
    public SensorStats Add(double value) => Count == 0
        ? First(value)
        : new SensorStats(value, Math.Min(Minimum, value), Math.Max(Maximum, value), Average + (value - Average) / (Count + 1), Count + 1);

    /// <summary>The same statistics without a current value (the sensor gave none in this tick).</summary>
    public SensorStats WithoutCurrent() => this with { Current = double.NaN };
}

/// <summary>A value of a sensor in the base unit of its kind (the status of a computer in the cloud: role → value). The unit follows from the kind.</summary>
public sealed record SensorValue(double Value, SensorKind Kind);

/// <summary>How much a source can read on this computer.</summary>
public enum SourceState
{
    /// <summary>Every sensor the hardware has.</summary>
    Full,

    /// <summary>Some sensors are missing (Windows without the sensor service: no CPU temperatures, voltages, SuperIO fans).</summary>
    Limited,

    /// <summary>No sensor at all (no source on this system, or it failed).</summary>
    Unavailable,
}

/// <summary>The state of the source in words (the overview's info bar, the settings tab "Sensoren"); <see cref="Hint"/> says what would help.</summary>
public sealed record SourceStatus(string SourceName, SourceState State, string Message, string? Hint = null);

/// <summary>
/// One tick of the hub: the time, the catalog (the same reference between ticks unless hardware changed), the statistics of every sensor that had
/// a value since the start (key → stats; <see cref="SensorStats.Current"/> NaN for a sensor without a value in this tick) and the state of the
/// source.
/// </summary>
public sealed record SensorSnapshot(DateTimeOffset Time, SensorCatalog Catalog, IReadOnlyDictionary<string, SensorStats> Stats, SourceStatus Status)
{
    public static SensorSnapshot Empty { get; } = new(DateTimeOffset.MinValue, SensorCatalog.Empty, new Dictionary<string, SensorStats>(),
        new SourceStatus("", SourceState.Unavailable, T("Keine Sensorquelle", "No sensor source")));

    /// <summary>The statistics of a sensor (null: it had no value yet; its Current is NaN when it has none in this tick).</summary>
    public SensorStats? StatsOf(string key) => Stats.TryGetValue(key, out var stats) ? stats : null;

    /// <summary>The value of a sensor in this tick (null: it gave none – not yet, or not now).</summary>
    public double? ValueOf(string key) => Stats.TryGetValue(key, out var stats) && stats.HasCurrent ? stats.Current : null;

    /// <summary>The value of the sensor with that role in this tick (null: this computer has none, or it gave no value now).</summary>
    public double? ValueOf(SensorRole role) => Catalog.FindRole(role) is { } sensor ? ValueOf(sensor.Key) : null;
}

/// <summary>The base unit of each kind (the unit every value is kept in).</summary>
public static class SensorUnits
{
    public static string BaseUnit(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "°C",
        SensorKind.Load or SensorKind.Control or SensorKind.Level or SensorKind.Humidity => "%",
        SensorKind.Clock => "MHz",
        SensorKind.Power => "W",
        SensorKind.Voltage => "V",
        SensorKind.Current => "A",
        SensorKind.Fan => "RPM",
        SensorKind.Flow => "L/h",
        SensorKind.Data => "GB",
        SensorKind.SmallData => "MB",
        SensorKind.Throughput => "B/s",
        SensorKind.Energy => "mWh",
        SensorKind.Frequency => "Hz",
        SensorKind.Factor => "×",
        SensorKind.TimeSpan => "s",
        SensorKind.Noise => "dBA",
        _ => "",
    };
}
