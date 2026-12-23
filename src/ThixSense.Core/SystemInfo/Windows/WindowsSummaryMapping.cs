using System.Globalization;
using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo.Windows;

/// <summary>
/// The pure parts of the Windows summary (no system call – tested): names of memory types, vendors, OS names, the kinds of drives and network
/// adapters, the placeholders boards write instead of a name.
/// </summary>
internal static class WindowsSummaryMapping
{
    private static readonly string[] Placeholders =
    [
        "To Be Filled By O.E.M.", "To be filled by O.E.M.", "Default string", "System Product Name", "System manufacturer", "System Version",
        "Not Applicable", "Not Specified", "None", "Unknown", "OEM", "O.E.M.", "Base Board Product Name", "Base Board Manufacturer",
    ];

    /// <summary>The SMBIOS memory type (type 17 "Memory Type", the same numbers as Win32_PhysicalMemory.SMBIOSMemoryType): 34 (0x22) = DDR5 …</summary>
    public static string? MemoryTypeName(int smbiosType) => smbiosType switch
    {
        0x12 => "DDR",
        0x13 => "DDR2",
        0x14 => "DDR2 FB-DIMM",
        0x18 => "DDR3",
        0x1A => "DDR4",
        0x1B => "LPDDR",
        0x1C => "LPDDR2",
        0x1D => "LPDDR3",
        0x1E => "LPDDR4",
        0x20 => "HBM",
        0x21 => "HBM2",
        0x22 => "DDR5",
        0x23 => "LPDDR5",
        0x24 => "HBM3",
        _ => null,
    };

    /// <summary>The SMBIOS form factor (type 17): 0x0D = SO-DIMM; "Onboard" = a row of chips on the board.</summary>
    public static string? FormFactorName(int smbiosFormFactor) => smbiosFormFactor switch
    {
        0x03 => "SIMM",
        0x09 => "DIMM",
        0x0B => "Onboard",
        0x0C => "RIMM",
        0x0D => "SO-DIMM",
        0x0F => "FB-DIMM",
        _ => null,
    };

    /// <summary>"AuthenticAMD" → "AMD", "GenuineIntel" → "Intel", else the first word of what the registry says.</summary>
    public static string? CpuVendor(string? vendorIdentifier, string? processorName)
    {
        var text = $"{vendorIdentifier} {processorName}";
        if (text.Contains("AMD", StringComparison.OrdinalIgnoreCase))
        {
            return "AMD";
        }

        if (text.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return "Intel";
        }

        if (text.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase) || text.Contains("Snapdragon", StringComparison.OrdinalIgnoreCase))
        {
            return "Qualcomm";
        }

        return Clean(vendorIdentifier)?.Split(' ')[0];
    }

    /// <summary>The maker of a graphics adapter from its name or the driver's manufacturer.</summary>
    public static string? GpuVendor(string name, string? manufacturer)
    {
        var text = $"{name} {manufacturer}";
        foreach (var (word, vendor) in new[] { ("NVIDIA", "NVIDIA"), ("AMD", "AMD"), ("Radeon", "AMD"), ("ATI", "AMD"), ("Intel", "Intel"), ("Qualcomm", "Qualcomm"), ("Microsoft", "Microsoft") })
        {
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return vendor;
            }
        }

        return Clean(manufacturer);
    }

    /// <summary>The registry says "Windows 10 Pro" on Windows 11 too: from build 22000 it is Windows 11.</summary>
    public static string OsName(string? productName, int? build)
    {
        var name = Clean(productName) ?? "Windows";
        return build >= 22000 ? name.Replace("Windows 10", "Windows 11", StringComparison.Ordinal) : name;
    }

    /// <summary>A driver date of the registry ("9-25-2025", month-day-year).</summary>
    public static DateTimeOffset? DriverDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTime.TryParseExact(text.Trim(), ["M-d-yyyy", "MM-dd-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? new DateTimeOffset(date, TimeSpan.Zero)
            : null;
    }

    /// <summary>How a network adapter is connected: IF_TYPE 71 Wi-Fi, a Bluetooth medium (10) or name, 6 Ethernet.</summary>
    public static NetworkKind NetworkKindOf(int interfaceType, int physicalMedium, string description)
    {
        if (physicalMedium == 10 || description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
        {
            return NetworkKind.Bluetooth;
        }

        return interfaceType switch
        {
            71 => NetworkKind.WiFi,
            6 => NetworkKind.Ethernet,
            _ => NetworkKind.Other,
        };
    }

    /// <summary>NVMe by its bus (17), else SSD / HDD by the seek penalty.</summary>
    public static DriveKind DriveKindOf(int busType, bool? incursSeekPenalty) => busType == 17 ? DriveKind.Nvme
        : incursSeekPenalty switch
        {
            false => DriveKind.Ssd,
            true => DriveKind.Hdd,
            _ => DriveKind.Unknown,
        };

    /// <summary>A name or null for the placeholders boards and SMBIOS write ("To Be Filled By O.E.M.", "Default string" …).</summary>
    public static string? Clean(string? text)
    {
        var trimmed = text?.Trim().Trim('\0').Trim();
        if (string.IsNullOrEmpty(trimmed) || Placeholders.Any(placeholder => string.Equals(trimmed, placeholder, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return trimmed;
    }
}
