using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Sensors.Mac;

namespace ThixSense.Core.SystemInfo.Mac;

/// <summary>A CPU cluster as sysctl tells it (hw.perflevelN): "Performance", "Efficiency", "Super"; a VM has one level "Standard".</summary>
internal sealed record MacPerformanceLevel(string Name, int PhysicalCores, int LogicalCores);

/// <summary>What sysctl and the IORegistry tell about this Mac at once (no program needed): the base of the system summary.</summary>
internal sealed record MacSystemFacts
{
    /// <summary>"Apple M3 Pro" or "Intel(R) Core(TM) i5-9600K CPU @ 3.70GHz" (the real chip also under Rosetta).</summary>
    public string ChipName { get; init; } = "";

    public bool IsAppleSilicon { get; init; }

    public bool IsTranslated { get; init; }

    public bool IsVirtualMachine { get; init; }

    /// <summary>hw.model: "Mac15,6".</summary>
    public string ModelIdentifier { get; init; } = "";

    /// <summary>"15.5".</summary>
    public string OsVersion { get; init; } = "";

    /// <summary>"24F74".</summary>
    public string OsBuild { get; init; } = "";

    public int? PhysicalCores { get; init; }

    public int? LogicalCores { get; init; }

    /// <summary>The clusters from the fastest (perflevel0) to the slowest; empty on Intel.</summary>
    public IReadOnlyList<MacPerformanceLevel> PerformanceLevels { get; init; } = [];

    public long? MemoryBytes { get; init; }

    /// <summary>Intel: hw.cpufrequency (the nominal clock).</summary>
    public double? NominalClockMhz { get; init; }

    /// <summary>Apple Silicon: the top of the P cluster's DVFS table; Intel: hw.cpufrequency_max when it is above the nominal clock.</summary>
    public double? MaxClockMhz { get; init; }

    public int? L1CacheKb { get; init; }

    public int? L2CacheKb { get; init; }

    public int? L3CacheKb { get; init; }

    /// <summary>The CPU flags as the system names them: "AdvSIMD", "FEAT_AES", "FEAT_SHA3", "FEAT_SME" (Apple Silicon); "SSE4.2", "AVX1.0", "AVX2" … (Intel).</summary>
    public IReadOnlyList<string> CpuFlags { get; init; } = [];

    public DateTimeOffset? BootTime { get; init; }

    /// <summary>The battery from AppleSmartBattery (null: none).</summary>
    public BatteryState? Battery { get; init; }
}

/// <summary>Reads <see cref="MacSystemFacts"/> (sysctl, IORegistry: a few milliseconds, no rights).</summary>
[SupportedOSPlatform("macos")]
internal static class MacSystemFactsReader
{
    private static readonly string[] ArmFlags =
        ["AdvSIMD", "neon", "arm.FEAT_AES", "arm.FEAT_SHA256", "arm.FEAT_SHA3", "arm.FEAT_SHA512", "arm.FEAT_BF16", "arm.FEAT_SME", "arm.FEAT_SME2"];

    public static MacSystemFacts Read()
    {
        var platform = MacPlatform.Read();
        var levels = PerformanceLevels();
        var nominal = Megahertz(Sysctl.GetInteger("hw.cpufrequency"));
        var maximum = platform.IsAppleSilicon ? TopClockMhz(platform) : Megahertz(Sysctl.GetInteger("hw.cpufrequency_max"));
        var fastest = levels.Count > 0 ? "hw.perflevel0." : "hw.";
        return new MacSystemFacts
        {
            ChipName = platform.ChipName,
            IsAppleSilicon = platform.IsAppleSilicon,
            IsTranslated = platform.IsTranslated,
            IsVirtualMachine = platform.IsVirtualMachine,
            ModelIdentifier = platform.Model,
            OsVersion = platform.OsVersion,
            OsBuild = Sysctl.GetString("kern.osversion") ?? "",
            PhysicalCores = (int?)Sysctl.GetInteger("hw.physicalcpu"),
            LogicalCores = (int?)Sysctl.GetInteger("hw.logicalcpu"),
            PerformanceLevels = levels,
            MemoryBytes = Sysctl.GetInteger("hw.memsize"),
            NominalClockMhz = platform.IsAppleSilicon ? null : nominal,
            MaxClockMhz = maximum > nominal || platform.IsAppleSilicon ? maximum : null,
            L1CacheKb = Kilobytes(Sysctl.GetInteger(fastest + "l1dcachesize") ?? Sysctl.GetInteger("hw.l1dcachesize")),
            L2CacheKb = Kilobytes(Sysctl.GetInteger(fastest + "l2cachesize") ?? Sysctl.GetInteger("hw.l2cachesize")),
            L3CacheKb = Kilobytes(Sysctl.GetInteger("hw.l3cachesize")),
            CpuFlags = platform.IsAppleSilicon ? ArmFlagsPresent() : IntelFlags(),
            BootTime = Sysctl.BootTime(),
            Battery = ReadBattery(),
        };
    }

    private static List<MacPerformanceLevel> PerformanceLevels()
    {
        var levels = new List<MacPerformanceLevel>();
        var count = Sysctl.GetInteger("hw.nperflevels") ?? 0;
        for (var level = 0; level < count && level < 8; level++)
        {
            levels.Add(new MacPerformanceLevel(Sysctl.GetString($"hw.perflevel{level}.name") ?? $"Level {level}",
                (int)(Sysctl.GetInteger($"hw.perflevel{level}.physicalcpu") ?? 0), (int)(Sysctl.GetInteger($"hw.perflevel{level}.logicalcpu") ?? 0)));
        }

        return levels;
    }

    private static List<string> ArmFlagsPresent() =>
        [.. ArmFlags.Where(flag => Sysctl.GetInteger($"hw.optional.{flag}") == 1).Select(flag => flag.Replace("arm.", "", StringComparison.Ordinal))];

    private static List<string> IntelFlags() =>
    [
        .. $"{Sysctl.GetString("machdep.cpu.features")} {Sysctl.GetString("machdep.cpu.leaf7_features")}"
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    ];

    /// <summary>The top of the P cluster's DVFS table (not in a VM: no pmgr node there).</summary>
    private static double? TopClockMhz(MacPlatform platform)
    {
        if (platform.IsVirtualMachine)
        {
            return null;
        }

        try
        {
            return SocFrequencyTables.Read()?.PerformanceMhz is { Length: > 0 } table ? table.Max() : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"System summary: the DVFS tables could not be read ({exception.GetType().Name}: {exception.Message})");
            return null;
        }
    }

    private static BatteryState? ReadBattery()
    {
        try
        {
            return BatteryReader.Read();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"System summary: the battery could not be read ({exception.GetType().Name}: {exception.Message})");
            return null;
        }
    }

    private static double? Megahertz(long? hertz) => hertz is > 0 ? hertz / 1e6 : null;

    private static int? Kilobytes(long? bytes) => bytes is > 0 && bytes / 1024 <= int.MaxValue ? (int)(bytes.Value / 1024) : null;
}
