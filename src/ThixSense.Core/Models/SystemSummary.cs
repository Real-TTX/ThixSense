namespace ThixSense.Core.Models;

/// <summary>
/// What the computer is made of (HWiNFO's "Summary"): the page "System", the report, and the status of a computer in the cloud. Every part is
/// optional – a system answers what it knows (a desktop has no battery, a Mac no BIOS, a VM hides much). Nothing that identifies the computer to a
/// stranger is in here: no serial number, no MAC address, no path.
/// </summary>
public sealed record SystemSummary
{
    public OsSummary? Os { get; init; }

    public ComputerSummary? Computer { get; init; }

    public CpuSummary? Cpu { get; init; }

    public IReadOnlyList<GpuSummary> Gpus { get; init; } = [];

    public MemorySummary? Memory { get; init; }

    public MotherboardSummary? Motherboard { get; init; }

    public IReadOnlyList<DriveSummary> Drives { get; init; } = [];

    public IReadOnlyList<DisplaySummary> Displays { get; init; } = [];

    public IReadOnlyList<NetworkAdapterSummary> NetworkAdapters { get; init; } = [];

    /// <summary>Null: the computer has no battery.</summary>
    public BatterySummary? Battery { get; init; }

    public static SystemSummary Empty { get; } = new();
}

/// <summary>
/// The operating system: "Windows 11 Pro", "24H2", build "26100.2605", "x64"; macOS: "macOS Sequoia", "15.5", "24F74", "arm64". <see cref="Uptime"/> is
/// how long the system ran when the summary was read (or shared); <see cref="BootTime"/> is when it started, so the uptime of any moment follows
/// (<see cref="UptimeAt"/>) – a summary kept for days still tells it right.
/// </summary>
public sealed record OsSummary(string Name, string? Version = null, string? Build = null, string? Architecture = null, DateTimeOffset? InstallDate = null,
    TimeSpan? Uptime = null)
{
    /// <summary>When the system started (UTC); null when unknown (a summary of an older ThixSense, a fixed one).</summary>
    public DateTimeOffset? BootTime { get; init; }

    /// <summary>How long the system has run at <paramref name="moment"/>: from <see cref="BootTime"/> when known, else <see cref="Uptime"/> as read.</summary>
    public TimeSpan? UptimeAt(DateTimeOffset moment) => BootTime is { } boot && moment >= boot ? moment - boot : Uptime;
}

/// <summary>The computer: its name, the model and maker ("ROG STRIX X670E-E" by ASUS, "MacBook Pro (14 Zoll, 2023)" by Apple).</summary>
public sealed record ComputerSummary(string Name, string? Model = null, string? Manufacturer = null);

/// <summary>The processor (the first one; servers with several sockets name the count in <see cref="Packages"/>).</summary>
public sealed record CpuSummary
{
    public string Name { get; init; } = "";

    /// <summary>"AMD", "Intel", "Apple".</summary>
    public string? Vendor { get; init; }

    public int? Cores { get; init; }

    public int? Threads { get; init; }

    /// <summary>Apple Silicon: the performance and efficiency cores.</summary>
    public int? PerformanceCores { get; init; }

    public int? EfficiencyCores { get; init; }

    public int? Packages { get; init; }

    public double? BaseClockMhz { get; init; }

    public double? MaxClockMhz { get; init; }

    public int? L1CacheKb { get; init; }

    public int? L2CacheKb { get; init; }

    public int? L3CacheKb { get; init; }

    /// <summary>"AM5", "LGA1700" (none on a Mac).</summary>
    public string? Socket { get; init; }

    /// <summary>"AVX2", "AVX-512", "SSE4.2", "AES", "NEON" …</summary>
    public IReadOnlyList<string> Features { get; init; } = [];
}

/// <summary>A graphics adapter: "NVIDIA GeForce RTX 4080" by NVIDIA, 16 GB, driver "566.36".</summary>
public sealed record GpuSummary(string Name, string? Vendor = null, long? MemoryBytes = null, string? DriverVersion = null, DateTimeOffset? DriverDate = null);

/// <summary>The main memory: the total and its modules.</summary>
public sealed record MemorySummary
{
    public long TotalBytes { get; init; }

    /// <summary>"DDR5", "LPDDR5" (null when unknown).</summary>
    public string? Type { get; init; }

    public IReadOnlyList<MemoryModuleSummary> Modules { get; init; } = [];

    /// <summary>The slots of the board, also the empty ones (null when unknown, on a Mac).</summary>
    public int? Slots { get; init; }

    /// <summary>The most memory the board takes, as its firmware says.</summary>
    public long? MaxBytes { get; init; }
}

/// <summary>One memory module: slot "DIMM_A2", 32 GB, 6000 MT/s, DDR5, "G.Skill", "F5-6000J3038F16G".</summary>
public sealed record MemoryModuleSummary(string? Slot, long SizeBytes, int? SpeedMts = null, string? Type = null, string? Manufacturer = null, string? PartNumber = null)
{
    /// <summary>The bank or channel: "P0 CHANNEL A".</summary>
    public string? Bank { get; init; }

    /// <summary>1 = single rank, 2 = dual rank … (null when the firmware does not say, on a Mac).</summary>
    public int? Ranks { get; init; }

    /// <summary>"DIMM", "SO-DIMM", "Onboard".</summary>
    public string? FormFactor { get; init; }

    /// <summary>The fastest the module can do as the firmware says; <see cref="SpeedMts"/> is what it runs at.</summary>
    public int? RatedSpeedMts { get; init; }

    /// <summary>The configured voltage in volts: 1.1.</summary>
    public double? Voltage { get; init; }

    public bool? IsEcc { get; init; }
}

/// <summary>The mainboard and its firmware: "ASUSTeK COMPUTER INC.", "ROG STRIX X670E-E GAMING WIFI", BIOS "American Megatrends Inc." "2613".</summary>
public sealed record MotherboardSummary(string? Manufacturer, string? Product, string? BiosVendor = null, string? BiosVersion = null, DateTimeOffset? BiosDate = null);

/// <summary>How a drive is built.</summary>
public enum DriveKind
{
    Unknown,
    Ssd,
    Hdd,
    Nvme,
}

/// <summary>A drive: "Samsung SSD 990 PRO 2TB", its size, the interface ("NVMe", "SATA", "Thunderbolt", "Apple Fabric") and its kind (no serial number).</summary>
public sealed record DriveSummary(string Model, long SizeBytes, string? Interface = null, DriveKind Kind = DriveKind.Unknown);

/// <summary>A screen: "DELL U2723QE", 3840 × 2160, 60 Hz.</summary>
public sealed record DisplaySummary(string Name, int? Width = null, int? Height = null, double? RefreshHz = null);

/// <summary>How a network adapter is connected.</summary>
public enum NetworkKind
{
    Other,
    Ethernet,
    WiFi,
    Bluetooth,
    Virtual,
}

/// <summary>A network adapter: "Intel(R) Ethernet Controller I226-V", Ethernet, 2,5 Gbit/s (no MAC address).</summary>
public sealed record NetworkAdapterSummary(string Name, NetworkKind Kind = NetworkKind.Other, long? SpeedBitsPerSecond = null);

/// <summary>The battery: design and full charge capacity (mWh), cycles, chemistry ("Li-ion"); the wear follows from the two capacities.</summary>
public sealed record BatterySummary(double? DesignCapacityMwh = null, double? FullChargeCapacityMwh = null, int? Cycles = null, string? Chemistry = null)
{
    /// <summary>Full charge capacity in percent of the design capacity (null when one of them is unknown).</summary>
    public double? HealthPercent => DesignCapacityMwh is > 0 && FullChargeCapacityMwh is { } full ? 100 * full / DesignCapacityMwh.Value : null;
}
