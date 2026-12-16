using System.Text.RegularExpressions;
using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo.Mac;

/// <summary>
/// The <see cref="SystemSummary"/> of a Mac from what sysctl tells (<see cref="MacSystemFacts"/>) and what system_profiler tells
/// (<see cref="MacProfile"/>, null when it failed) – pure, tested with fixtures. sysctl wins for the counts (cores, memory: system_profiler changed
/// the format of number_processors twice), system_profiler gives the names. Nothing that identifies the Mac goes in: no serial number, no UUID, no
/// MAC or IP address.
/// </summary>
internal static partial class MacSummaryBuilder
{
    /// <summary>The CPU features shown, in this order, and the flags that mean them (Intel machdep.cpu.features / leaf7, Apple hw.optional).</summary>
    private static readonly (string Feature, string[] Flags)[] FeatureFlags =
    [
        ("SSE4.2", ["SSE4.2"]),
        ("AVX", ["AVX1.0"]),
        ("AVX2", ["AVX2"]),
        ("AVX-512", ["AVX512F"]),
        ("NEON", ["AdvSIMD", "neon"]),
        ("AES", ["AES", "FEAT_AES"]),
        ("SHA", ["SHA", "FEAT_SHA256"]),
        ("SHA3", ["FEAT_SHA3"]),
        ("BF16", ["FEAT_BF16"]),
        ("SME", ["FEAT_SME"]),
    ];

    public static SystemSummary Build(MacSystemFacts facts, MacProfile? profile, string computerName, DateTimeOffset now)
    {
        profile ??= MacProfile.Empty;
        return new SystemSummary
        {
            Os = Os(facts, now),
            Computer = new ComputerSummary(computerName, ModelText(profile.Hardware?.ModelName, Identifier(facts, profile)), "Apple"),
            Cpu = Cpu(facts, profile),
            Gpus = [.. profile.Gpus.Select(gpu => new GpuSummary(gpu.Cores is { } cores ? F("{0} ({1} Kerne)", "{0} ({1} cores)", gpu.Name, cores) : gpu.Name, gpu.Vendor, gpu.VramBytes))],
            Memory = Memory(facts, profile),
            Motherboard = Motherboard(facts, profile),
            Drives = [.. profile.Drives.Select(drive => new DriveSummary(drive.Model, drive.SizeBytes ?? 0, drive.Protocol, drive.Kind))],
            Displays = [.. profile.Gpus.SelectMany(gpu => gpu.Displays).OrderByDescending(display => display.IsMain)
                .Select(display => new DisplaySummary(display.Name, display.Width, display.Height, display.RefreshHz))],
            NetworkAdapters = [.. profile.Network.OrderBy(service => service.ServiceOrder ?? int.MaxValue)
                .Select(service => new NetworkAdapterSummary(AdapterName(service), KindOf(service), service.SpeedBitsPerSecond))],
            Battery = Battery(facts, profile),
        };
    }

    /// <summary>"macOS Sequoia" for 15.x, "macOS Tahoe" for 26.x …; "macOS" for a version this table does not know.</summary>
    public static string MacOsName(string version)
    {
        var major = version.Split('.')[0];
        var name = major switch
        {
            "11" => "Big Sur",
            "12" => "Monterey",
            "13" => "Ventura",
            "14" => "Sonoma",
            "15" => "Sequoia",
            "26" => "Tahoe",
            _ => null,
        };
        return name is null ? "macOS" : $"macOS {name}";
    }

    /// <summary>"MacBook Pro (Mac15,6)", or the one of both that is known, or null.</summary>
    public static string? ModelText(string? name, string? identifier)
    {
        var hasName = !string.IsNullOrWhiteSpace(name);
        var hasIdentifier = !string.IsNullOrWhiteSpace(identifier);
        if (hasName && hasIdentifier)
        {
            return $"{name!.Trim()} ({identifier!.Trim()})";
        }

        return hasName ? name!.Trim() : hasIdentifier ? identifier!.Trim() : null;
    }

    /// <summary>The features of the CPU flags, in the order of <see cref="FeatureFlags"/>.</summary>
    public static List<string> CpuFeatures(IEnumerable<string> flags)
    {
        var present = flags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. FeatureFlags.Where(entry => entry.Flags.Any(present.Contains)).Select(entry => entry.Feature)];
    }

    /// <summary>How a network service is connected: AirPort/Wi-Fi, Ethernet, Bluetooth, the virtual ones (bridge, VPN, tunnels), else Other.</summary>
    public static NetworkKind KindOf(MacNetworkService service)
    {
        var type = service.Type?.Trim().ToLowerInvariant() ?? "";
        if (type is "airport" or "wi-fi" or "wifi" or "ieee80211")
        {
            return NetworkKind.WiFi;
        }

        if (type == "ethernet")
        {
            return NetworkKind.Ethernet;
        }

        if (type.StartsWith("bluetooth", StringComparison.Ordinal))
        {
            return NetworkKind.Bluetooth;
        }

        return type is "bridge" or "vpn" or "ipsec" or "ppp" or "l2tp" or "pptp" or "6to4" or "vlan" or "bond" || type.Contains("tunnel", StringComparison.Ordinal)
            ? NetworkKind.Virtual
            : NetworkKind.Other;
    }

    private static OsSummary Os(MacSystemFacts facts, DateTimeOffset now)
    {
        TimeSpan? uptime = facts.BootTime is { } boot && boot <= now ? now - boot : null;
        return new OsSummary(MacOsName(facts.OsVersion), Blank(facts.OsVersion), Blank(facts.OsBuild), facts.IsAppleSilicon ? "arm64" : "x64", null,
            uptime);
    }

    private static CpuSummary Cpu(MacSystemFacts facts, MacProfile profile)
    {
        var hardware = profile.Hardware;
        var efficiency = facts.PerformanceLevels.Count > 1
            ? facts.PerformanceLevels.Where(level => level.Name.Equals("Efficiency", StringComparison.OrdinalIgnoreCase)).Sum(level => level.PhysicalCores)
            : (int?)null;
        var performance = facts.PerformanceLevels.Count > 1
            ? facts.PerformanceLevels.Where(level => !level.Name.Equals("Efficiency", StringComparison.OrdinalIgnoreCase)).Sum(level => level.PhysicalCores)
            : (int?)null;
        return new CpuSummary
        {
            Name = ProcessorName(facts, hardware),
            Vendor = facts.IsAppleSilicon ? "Apple" : "Intel",
            Cores = facts.PhysicalCores ?? hardware?.Processors,
            Threads = facts.LogicalCores,
            PerformanceCores = performance,
            EfficiencyCores = efficiency,
            Packages = hardware?.Packages ?? 1,
            BaseClockMhz = facts.IsAppleSilicon ? null : facts.NominalClockMhz ?? hardware?.CpuClockMhz,
            MaxClockMhz = facts.MaxClockMhz,
            L1CacheKb = facts.L1CacheKb,
            L2CacheKb = facts.L2CacheKb ?? hardware?.L2CacheKbPerCore,
            L3CacheKb = facts.L3CacheKb ?? hardware?.L3CacheKb,
            Features = CpuFeatures(facts.CpuFlags),
        };
    }

    /// <summary>Apple Silicon: the chip ("Apple M3 Pro"; system_profiler's chip_type when sysctl does not name it, as under Rosetta); Intel: the brand string.</summary>
    private static string ProcessorName(MacSystemFacts facts, MacHardwareProfile? hardware)
    {
        var brand = Whitespace().Replace(facts.ChipName, " ").Trim();
        if (facts.IsAppleSilicon && !brand.StartsWith("Apple", StringComparison.Ordinal))
        {
            return hardware?.Chip ?? brand;
        }

        return brand.Length > 0 ? brand : hardware?.Chip ?? hardware?.CpuType ?? "";
    }

    private static MemorySummary? Memory(MacSystemFacts facts, MacProfile profile)
    {
        var total = facts.MemoryBytes ?? profile.Memory?.TotalBytes;
        if (total is not > 0)
        {
            return null;
        }

        return new MemorySummary
        {
            TotalBytes = total.Value,
            Type = profile.Memory?.Type,
            Modules = [.. (profile.Memory?.Modules ?? []).Select(module =>
                new MemoryModuleSummary(module.Slot, module.SizeBytes ?? 0, module.SpeedMts, module.Type, module.Manufacturer, module.PartNumber))],
        };
    }

    /// <summary>A Mac has no mainboard of its own name: the model identifier and the system firmware stand for it.</summary>
    private static MotherboardSummary? Motherboard(MacSystemFacts facts, MacProfile profile)
    {
        var identifier = Identifier(facts, profile);
        var firmware = profile.Hardware?.Firmware;
        if (identifier is null && firmware is null)
        {
            return null;
        }

        return new MotherboardSummary("Apple", identifier, firmware is null ? null : "Apple", firmware);
    }

    private static string? Identifier(MacSystemFacts facts, MacProfile profile) => Blank(facts.ModelIdentifier) ?? Blank(profile.Hardware?.ModelIdentifier);

    private static string AdapterName(MacNetworkService service) =>
        string.IsNullOrWhiteSpace(service.Interface) ? service.Name : $"{service.Name} ({service.Interface})";

    /// <summary>
    /// The battery: design and full charge capacity from AppleSmartBattery (mAh × the present voltage: the ratio – the health – is exact), the cycles;
    /// without AppleSmartBattery only the cycles of system_profiler. Null without a battery.
    /// </summary>
    private static BatterySummary? Battery(MacSystemFacts facts, MacProfile profile)
    {
        var battery = facts.Battery;
        var power = profile.Power;
        if (battery is null && power is null)
        {
            return null;
        }

        var voltage = battery?.Voltage;
        return new BatterySummary(battery?.DesignCapacityMah * voltage, battery?.FullChargeCapacityMah * voltage, battery?.CycleCount ?? power?.CycleCount,
            "Li-ion");
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
