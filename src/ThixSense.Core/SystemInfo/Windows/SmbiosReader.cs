using System.Runtime.Versioning;
using static ThixSense.Core.SystemInfo.Windows.WindowsSummaryMapping;

namespace ThixSense.Core.SystemInfo.Windows;

/// <summary>A memory module of the SMBIOS table (type 17): slot, size, speed, type number, maker, part number – no serial number.</summary>
internal sealed record SmbiosMemory(string? Slot, long SizeBytes, int? SpeedMts, int Type, string? Manufacturer, string? PartNumber);

/// <summary>What the SMBIOS tables say (system, board, BIOS, processor, memory) – nothing identifying (no serial numbers, no UUID).</summary>
internal sealed record SmbiosFacts(string? SystemManufacturer, string? SystemProduct, string? BoardManufacturer, string? BoardProduct, string? BiosVendor,
    string? BiosVersion, DateTimeOffset? BiosDate, int? CpuMaxSpeedMhz, string? CpuSocket, IReadOnlyList<SmbiosMemory> Memory);

/// <summary>
/// The SMBIOS tables through LibreHardwareMonitor's <c>SMBios</c> (GetSystemFirmwareTable "RSMB", no rights, 3–8 ms). Only in the Windows build
/// (LHM is referenced there only); elsewhere null.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SmbiosReader
{
    public static SmbiosFacts? Read()
    {
#if WINDOWS
        var smbios = new LibreHardwareMonitor.Hardware.SMBios();
        var processor = smbios.Processors?.FirstOrDefault();
        var memory = (smbios.MemoryDevices ?? [])
            .Where(device => device.Size > 0)
            .Select(device => new SmbiosMemory(
                Clean(device.DeviceLocator),
                device.Size * 1024L * 1024,
                device.ConfiguredSpeed > 0 ? device.ConfiguredSpeed : device.Speed > 0 ? device.Speed : null,
                (int)device.Type,
                Clean(device.ManufacturerName),
                Clean(device.PartNumber)))
            .ToList();
        return new SmbiosFacts(
            Clean(smbios.System?.ManufacturerName),
            Clean(smbios.System?.ProductName),
            Clean(smbios.Board?.ManufacturerName),
            Clean(smbios.Board?.ProductName),
            Clean(smbios.Bios?.Vendor),
            Clean(smbios.Bios?.Version),
            smbios.Bios?.Date is { } date ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), TimeSpan.Zero) : null,
            processor is { MaxSpeed: > 0 } ? processor.MaxSpeed : null,
            Clean(processor?.SocketDesignation),
            memory);
#else
        return null;
#endif
    }
}
