using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Runtime.Versioning;
using Microsoft.Win32;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows.Native;
using ThixSense.Core.SystemInfo.Windows;
using static ThixSense.Core.SystemInfo.Windows.WindowsSummaryMapping;

namespace ThixSense.Core.SystemInfo;

/// <summary>
/// The system summary of Windows without administrator rights and without WMI (research §6; WMI breaks when trimmed): the registry (Windows,
/// processor), GetLogicalProcessorInformationEx (cores, threads, caches), the SMBIOS tables (model, board, BIOS, memory modules, boost clock,
/// socket), SetupAPI and the drivers' keys (graphics), IOCTLs (drives), QueryDisplayConfig (screens), GetIfTable2 (network), the battery IOCTL.
/// Each part on its own: a part that fails is left out, never the whole summary. Nothing identifying (no serial number, no MAC address).
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsSystemInfo
{
    /// <summary>PF_VIRT_FIRMWARE_ENABLED: virtualization is on in the firmware.</summary>
    private const int VirtualizationFeature = 21;

    public static SystemSummary? Read()
    {
        var smbios = Part("SMBIOS", SmbiosReader.Read);
        var topology = Part("processor topology", CpuTopology.Read);
        return new SystemSummary
        {
            Os = Part("Windows", ReadOs),
            Computer = new ComputerSummary(AppInfo.MachineName, smbios?.SystemProduct, smbios?.SystemManufacturer),
            Cpu = Part("processor", () => ReadCpu(topology, smbios)),
            Gpus = Part("graphics", WindowsDevices.GraphicsAdapters) ?? [],
            Memory = Part("memory", () => ReadMemory(smbios)),
            Motherboard = smbios is null || (smbios.BoardProduct is null && smbios.BiosVersion is null)
                ? null
                : new MotherboardSummary(smbios.BoardManufacturer, smbios.BoardProduct, smbios.BiosVendor, smbios.BiosVersion, smbios.BiosDate),
            Drives = Part("drives", ReadDrives) ?? [],
            Displays = Part("displays", WindowsDevices.Displays) ?? [],
            NetworkAdapters = Part("network", ReadNetworkAdapters) ?? [],
            Battery = Part("battery", WindowsDevices.Battery),
        };
    }

    private static OsSummary ReadOs()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = int.TryParse(key?.GetValue("CurrentBuild") as string, out var number) ? number : (int?)null;
        var revision = key?.GetValue("UBR") is int ubr ? ubr : (int?)null;
        var installed = key?.GetValue("InstallDate") is int seconds && seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds((uint)seconds) : (DateTimeOffset?)null;
        return new OsSummary(OsName(key?.GetValue("ProductName") as string, build), Clean(key?.GetValue("DisplayVersion") as string),
            build is null ? null : revision is null ? $"{build}" : $"{build}.{revision}",
            RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant() switch { "x64" => "x64", "arm64" => "ARM64", var other => other },
            installed, TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    private static CpuSummary ReadCpu(CpuTopologyInfo? topology, SmbiosFacts? smbios)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var name = Clean(key?.GetValue("ProcessorNameString") as string) ?? T("Prozessor", "Processor");
        var baseClock = key?.GetValue("~MHz") is int megahertz && megahertz > 0 ? megahertz : (double?)null;
        return new CpuSummary
        {
            Name = name,
            Vendor = CpuVendor(key?.GetValue("VendorIdentifier") as string, name),
            Cores = topology?.Cores.Count,
            Threads = topology?.Threads ?? Environment.ProcessorCount,
            PerformanceCores = topology is { IsHybrid: true } ? topology.PerformanceCores : null,
            EfficiencyCores = topology is { IsHybrid: true } ? topology.EfficiencyCores : null,
            Packages = topology?.Packages,
            BaseClockMhz = baseClock,
            MaxClockMhz = smbios?.CpuMaxSpeedMhz is { } max && max > (baseClock ?? 0) ? max : baseClock,
            L1CacheKb = topology?.CacheKb(1) is > 0 and var l1 ? l1 : null,
            L2CacheKb = topology?.CacheKb(2) is > 0 and var l2 ? l2 : null,
            L3CacheKb = topology?.CacheKb(3) is > 0 and var l3 ? l3 : null,
            Socket = smbios?.CpuSocket,
            Features = Features(),
        };
    }

    /// <summary>
    /// The instruction set extensions this processor offers and whether virtualization is on in the firmware. On an ARM processor ThixSense (an x64
    /// program) runs emulated, and .NET would see the emulator's x86 extensions: there the processor's own features come from Windows
    /// (<see cref="ArmFeatures"/>).
    /// </summary>
    private static IReadOnlyList<string> Features()
    {
        if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
        {
            return ArmFeatures(WindowsNative.IsProcessorFeaturePresent);
        }

        var features = new List<string>();
        void Add(bool supported, string name)
        {
            if (supported)
            {
                features.Add(name);
            }
        }

        Add(Sse42.IsSupported, "SSE4.2");
        Add(Avx.IsSupported, "AVX");
        Add(Avx2.IsSupported, "AVX2");
        Add(Avx512F.IsSupported, "AVX-512");
        Add(Fma.IsSupported, "FMA3");
        Add(System.Runtime.Intrinsics.X86.Aes.IsSupported, "AES");
        Add(AdvSimd.IsSupported, "NEON");
        Add(System.Runtime.Intrinsics.Arm.Aes.IsSupported, "AES");
        Add(WindowsNative.IsProcessorFeaturePresent(VirtualizationFeature), T("Virtualisierung", "Virtualization"));
        return features.Distinct().ToList();
    }

    /// <summary>
    /// The features of an ARM processor as Windows reports them (IsProcessorFeaturePresent – the native processor, also for an emulated program):
    /// PF_ARM_V8_INSTRUCTIONS_AVAILABLE 29 → NEON, PF_ARM_V8_CRYPTO_INSTRUCTIONS_AVAILABLE 30 → AES and SHA, PF_ARM_V8_CRC32 31 → CRC32,
    /// PF_ARM_V81_ATOMIC 34 → LSE, PF_ARM_V82_DP 43 → DotProd, PF_ARM_SVE 46 → SVE, PF_VIRT_FIRMWARE_ENABLED 21 → virtualization. Pure.
    /// </summary>
    internal static IReadOnlyList<string> ArmFeatures(Func<int, bool> isPresent)
    {
        (int Feature, string[] Names)[] table =
        [
            (29, ["NEON"]), (30, ["AES", "SHA"]), (31, ["CRC32"]), (34, ["LSE"]), (43, ["DotProd"]), (46, ["SVE"]), (VirtualizationFeature, [T("Virtualisierung", "Virtualization")]),
        ];
        return table.Where(entry => isPresent(entry.Feature)).SelectMany(entry => entry.Names).ToList();
    }

    private static MemorySummary? ReadMemory(SmbiosFacts? smbios)
    {
        var total = WindowsNative.GetPhysicallyInstalledSystemMemory(out var kilobytes) && kilobytes > 0
            ? (long)kilobytes * 1024
            : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var modules = smbios?.Memory.Modules
            .Select(module => new MemoryModuleSummary(module.Slot, module.SizeBytes, module.SpeedMts, MemoryTypeName(module.Type), module.Manufacturer, module.PartNumber)
            {
                Bank = module.Bank, Ranks = module.Ranks, FormFactor = module.FormFactor, RatedSpeedMts = module.RatedSpeedMts, Voltage = module.Voltage, IsEcc = module.IsEcc,
            })
            .ToList() ?? [];
        return new MemorySummary
        {
            TotalBytes = total, Type = modules.Select(module => module.Type).FirstOrDefault(type => type is not null), Modules = modules,
            Slots = smbios?.Memory.Slots, MaxBytes = smbios?.Memory.MaxBytes,
        };
    }

    private static IReadOnlyList<DriveSummary> ReadDrives()
    {
        var drives = new List<DriveSummary>();
        foreach (var number in PhysicalDrives.Numbers())
        {
            using var handle = PhysicalDrives.Open(number);
            if (handle is not null && PhysicalDrives.Identify(handle, number) is { } identity)
            {
                drives.Add(new DriveSummary(identity.Model, identity.SizeBytes, PhysicalDrives.BusTypeName(identity.BusType),
                    DriveKindOf(identity.BusType, identity.IncursSeekPenalty)));
            }
        }

        return drives;
    }

    private static IReadOnlyList<NetworkAdapterSummary> ReadNetworkAdapters() => NetworkInterfaces.Read()
        .Where(row => row.IsHardware)
        .DistinctBy(row => row.Id)
        .Select(row => new NetworkAdapterSummary(row.Description.Length > 0 ? row.Description : row.Alias, NetworkKindOf(row.Type, row.PhysicalMedium, row.Description),
            row.IsUp && row.ReceiveLinkSpeed > 0 ? row.ReceiveLinkSpeed : null))
        .ToList();

    /// <summary>One part of the summary: what fails is logged and left out.</summary>
    private static T? Part<T>(string name, Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"System summary: {name} could not be read ({exception.GetType().Name}: {exception.Message})");
            return default;
        }
    }
}
