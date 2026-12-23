using System.Runtime.Versioning;
using ThixSense.Core.Sensors.Windows.Native;
using static ThixSense.Core.SystemInfo.Windows.WindowsSummaryMapping;

namespace ThixSense.Core.SystemInfo.Windows;

/// <summary>What the SMBIOS tables say (system, board, BIOS, processor, memory) – nothing identifying (no serial numbers, no UUID).</summary>
internal sealed record SmbiosFacts(string? SystemManufacturer, string? SystemProduct, string? BoardManufacturer, string? BoardProduct, string? BiosVendor,
    string? BiosVersion, DateTimeOffset? BiosDate, int? CpuMaxSpeedMhz, string? CpuSocket, SmbiosMemoryFacts Memory);

/// <summary>
/// The SMBIOS tables through LibreHardwareMonitor's <c>SMBios</c> (GetSystemFirmwareTable "RSMB", no rights, 3–8 ms), the memory
/// from the same table through <see cref="SmbiosMemoryTable"/>. Only in the Windows build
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
            SmbiosMemoryTable.Parse(WindowsNative.SmbiosTable()));
#else
        return null;
#endif
    }
}
