using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo.Mac;

/// <summary>SPHardwareDataType: the model and, on Intel, the processor as system_profiler names them (no serial number, no UUID).</summary>
/// <param name="ModelName">"MacBook Pro", "iMac".</param>
/// <param name="ModelIdentifier">"Mac15,6", "iMac19,1".</param>
/// <param name="Chip">Apple Silicon: "Apple M3 Pro".</param>
/// <param name="CpuType">Intel: "6-Core Intel Core i5".</param>
/// <param name="CpuClockMhz">Intel: current_processor_speed ("3,7 GHz" → 3700).</param>
/// <param name="Processors">Intel: number_processors (the cores); Apple Silicon has a text there ("proc 12:6:6") whose order changed: not used.</param>
/// <param name="Firmware">boot_rom_version ("11881.61.3").</param>
internal sealed record MacHardwareProfile(string? ModelName, string? ModelIdentifier, string? Chip, string? CpuType, double? CpuClockMhz, int? Processors,
    int? Packages, int? L2CacheKbPerCore, int? L3CacheKb, long? MemoryBytes, string? Firmware);

/// <summary>A screen of SPDisplaysDataType: name, physical pixels, refresh rate.</summary>
internal sealed record MacDisplayProfile(string Name, int? Width, int? Height, double? RefreshHz, bool IsMain, bool IsInternal);

/// <summary>A graphics processor of SPDisplaysDataType with the screens on it.</summary>
/// <param name="Vendor">"Apple", "AMD", "Intel".</param>
/// <param name="Cores">Apple Silicon: sppci_cores.</param>
/// <param name="VramBytes">Dedicated memory (spdisplays_vram), null for shared memory.</param>
internal sealed record MacGpuProfile(string Name, string? Vendor, int? Cores, long? VramBytes, IReadOnlyList<MacDisplayProfile> Displays);

/// <summary>A populated memory slot (Intel Macs).</summary>
internal sealed record MacMemoryModule(string Slot, long? SizeBytes, string? Type, int? SpeedMts, string? Manufacturer, string? PartNumber);

/// <summary>SPMemoryDataType: Apple Silicon has unified memory (one item, no modules), Intel Macs list their slots.</summary>
internal sealed record MacMemoryProfile(long? TotalBytes, string? Type, string? Manufacturer, bool? IsUpgradeable, IReadOnlyList<MacMemoryModule> Modules);

/// <summary>A drive of SPNVMeDataType or SPSerialATADataType (no serial number).</summary>
/// <param name="Protocol">"NVMe", "SATA".</param>
internal sealed record MacDriveProfile(string Model, string? BsdName, long? SizeBytes, string Protocol, DriveKind Kind, bool IsRemovable);

/// <summary>SPPowerDataType: the battery (null on desktops).</summary>
/// <param name="Condition">"Good", "Normal", "Service Recommended".</param>
/// <param name="MaximumCapacityPercent">"87 %" → 87.</param>
internal sealed record MacPowerProfile(int? CycleCount, string? Condition, double? MaximumCapacityPercent, int? StateOfCharge, bool? IsCharging, int? ChargerWatts);

/// <summary>A network service of SPNetworkDataType (no address, no MAC address: only whether it has an address).</summary>
/// <param name="Name">The localized service name: "WLAN", "Wi-Fi", "Ethernet", "Thunderbolt Bridge".</param>
/// <param name="Interface">"en0".</param>
/// <param name="Type">"AirPort", "Ethernet", "Bridge", "VPN" …</param>
/// <param name="ServiceOrder">0 = the first service (the primary one when it is active).</param>
internal sealed record MacNetworkService(string Name, string? Interface, string? Type, bool HasAddress, int? ServiceOrder, long? SpeedBitsPerSecond);

/// <summary>What system_profiler tells that the summary and the sensor names need – nothing personal (serials, UUIDs, MAC and IP addresses are left out).</summary>
internal sealed record MacProfile(MacHardwareProfile? Hardware, IReadOnlyList<MacGpuProfile> Gpus, MacMemoryProfile? Memory, IReadOnlyList<MacDriveProfile> Drives,
    MacPowerProfile? Power, IReadOnlyList<MacNetworkService> Network)
{
    public static MacProfile Empty { get; } = new(null, [], null, [], null, []);
}
