using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows.Native;
using static ThixSense.Core.SystemInfo.Windows.WindowsSummaryMapping;

namespace ThixSense.Core.SystemInfo.Windows;

/// <summary>
/// The devices of the summary without rights and without WMI (WMI breaks when trimmed, research §7): graphics adapters (SetupAPI + the driver's
/// registry key), screens (QueryDisplayConfig), the battery (IOCTL_BATTERY_QUERY_INFORMATION).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDevices
{
    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly Guid BatteryInterface = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    /// <summary>
    /// The graphics adapters that are present and real (<see cref="IsPhysicalAdapter"/>: on PCI, or – the GPU of an ARM SoC, Qualcomm Adreno – on
    /// ACPI; not the "Microsoft Remote Display Adapter" of an RDP session, not the basic render driver): name, maker, memory
    /// (HardwareInformation.qwMemorySize of the driver key – Win32_VideoController.AdapterRAM stops at 4 GB), driver version and date.
    /// </summary>
    public static IReadOnlyList<GpuSummary> GraphicsAdapters()
    {
        var set = WindowsNative.SetupDiGetClassDevs(DisplayClass, 0, 0, WindowsNative.DigcfPresent);
        if (set == -1 || set == 0)
        {
            return [];
        }

        try
        {
            var adapters = new List<GpuSummary>();
            for (uint index = 0; WindowsNative.EnumDevice(set, index) is { } device; index++)
            {
                var instance = WindowsNative.DeviceInstanceId(set, device);
                if (!IsPhysicalAdapter(instance))
                {
                    continue;
                }

                var name = WindowsNative.DeviceProperty(set, device, 0) ?? T("Grafikkarte", "Graphics card");
                var manufacturer = WindowsNative.DeviceProperty(set, device, 11);
                var driver = WindowsNative.DeviceProperty(set, device, 9);
                using var driverKey = driver is null ? null : Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
                adapters.Add(new GpuSummary(name, GpuVendor(name, manufacturer), MemoryOf(driverKey), Clean(driverKey?.GetValue("DriverVersion") as string),
                    DriverDate(driverKey?.GetValue("DriverDate") as string)));
            }

            return adapters;
        }
        finally
        {
            WindowsNative.SetupDiDestroyDeviceInfoList(set);
        }
    }

    /// <summary>
    /// Whether a display adapter is real hardware by its device instance: PCI (graphics cards, the integrated graphics of x86 processors) or ACPI
    /// (the GPU inside an ARM SoC); not ROOT\ (the basic render driver, virtual adapters) nor SWD\ (the remote display of an RDP session). Pure.
    /// </summary>
    internal static bool IsPhysicalAdapter(string? instanceId) =>
        instanceId is not null && (instanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) || instanceId.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase));

    /// <summary>The active screens: name (from the monitor, else "Bildschirm n"), resolution of the source mode, refresh rate.</summary>
    public static IReadOnlyList<DisplaySummary> Displays()
    {
        const uint onlyActivePaths = 2;
        if (WindowsNative.GetDisplayConfigBufferSizes(onlyActivePaths, out var pathCount, out var modeCount) != 0 || pathCount == 0)
        {
            return [];
        }

        var paths = new byte[pathCount * 72];
        var modes = new byte[modeCount * 64];
        if (WindowsNative.QueryDisplayConfig(onlyActivePaths, ref pathCount, paths, ref modeCount, modes) != 0)
        {
            return [];
        }

        var displays = new List<DisplaySummary>();
        for (var index = 0; index < pathCount; index++)
        {
            var path = paths.AsSpan(index * 72, 72);
            var sourceMode = BinaryPrimitives.ReadInt32LittleEndian(path[12..]);
            var outputTechnology = BinaryPrimitives.ReadInt32LittleEndian(path[36..]);
            var numerator = BinaryPrimitives.ReadUInt32LittleEndian(path[48..]);
            var denominator = BinaryPrimitives.ReadUInt32LittleEndian(path[52..]);

            var request = new byte[420];
            BinaryPrimitives.WriteInt32LittleEndian(request, 2); // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
            BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4), request.Length);
            path.Slice(20, 12).CopyTo(request.AsSpan(8)); // the target's adapter id and id
            var friendly = WindowsNative.DisplayConfigGetDeviceInfo(request) == 0 ? Encoding.Unicode.GetString(request, 36, 128).TrimEnd('\0').Trim() : "";

            int? width = null;
            int? height = null;
            if (sourceMode >= 0 && sourceMode < modeCount)
            {
                var mode = modes.AsSpan(sourceMode * 64, 64);
                width = BinaryPrimitives.ReadInt32LittleEndian(mode[16..]);
                height = BinaryPrimitives.ReadInt32LittleEndian(mode[20..]);
            }

            var name = friendly.Length > 0 ? friendly
                : outputTechnology == unchecked((int)0x80000000) ? T("Interner Bildschirm", "Built-in display")
                : F("Bildschirm {0}", "Display {0}", index + 1);
            displays.Add(new DisplaySummary(name, width, height, denominator == 0 ? null : Math.Round(numerator / (double)denominator, 2)));
        }

        return displays;
    }

    /// <summary>The battery (null: none – GetSystemPowerStatus says 128): capacities in mWh, cycles, chemistry of the first battery.</summary>
    public static BatterySummary? Battery()
    {
        if (WindowsNative.SystemPowerStatus() is not { } status || (status[1] & 0x80) != 0 || status[1] == 0xFF)
        {
            return null;
        }

        var set = WindowsNative.SetupDiGetClassDevs(BatteryInterface, 0, 0, WindowsNative.DigcfPresent | WindowsNative.DigcfDeviceInterface);
        if (set == -1 || set == 0)
        {
            return new BatterySummary();
        }

        try
        {
            for (uint index = 0; WindowsNative.DeviceInterfacePath(set, BatteryInterface, index) is { } devicePath; index++)
            {
                if (ReadBattery(devicePath) is { } battery)
                {
                    return battery;
                }
            }

            return new BatterySummary();
        }
        finally
        {
            WindowsNative.SetupDiDestroyDeviceInfoList(set);
        }
    }

    /// <summary>
    /// BATTERY_INFORMATION (IOCTL_BATTERY_QUERY_INFORMATION, level 0 after IOCTL_BATTERY_QUERY_TAG): Capabilities @0 (0x40000000 = relative
    /// capacities, no mWh), Chemistry char[4] @8, DesignedCapacity @12, FullChargedCapacity @16, CycleCount @32.
    /// </summary>
    internal static BatterySummary? ParseBatteryInformation(ReadOnlySpan<byte> information)
    {
        if (information.Length < 36)
        {
            return null;
        }

        var relative = (BinaryPrimitives.ReadUInt32LittleEndian(information) & 0x40000000) != 0;
        var chemistry = Encoding.ASCII.GetString(information.Slice(8, 4)).TrimEnd('\0').Trim();
        var designed = BinaryPrimitives.ReadUInt32LittleEndian(information[12..]);
        var full = BinaryPrimitives.ReadUInt32LittleEndian(information[16..]);
        var cycles = BinaryPrimitives.ReadUInt32LittleEndian(information[32..]);
        return new BatterySummary(
            relative || designed == 0 ? null : designed,
            relative || full == 0 ? null : full,
            cycles > 0 ? (int)cycles : null,
            ChemistryName(chemistry));
    }

    private static string? ChemistryName(string code) => code.ToUpperInvariant() switch
    {
        "" => null,
        "LION" or "LI-I" => "Li-Ion",
        "LIP" or "LIPO" => "Li-Polymer",
        "NIMH" => "NiMH",
        "NICD" => "NiCd",
        "PBAC" => T("Blei", "Lead acid"),
        _ => code,
    };

    private static BatterySummary? ReadBattery(string devicePath)
    {
        const uint queryTag = 0x00294040;
        const uint queryInformation = 0x00294044;
        using var handle = WindowsNative.CreateFile(devicePath, WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareReadWrite, 0,
            WindowsNative.OpenExisting, 0, 0);
        if (handle.IsInvalid)
        {
            return null;
        }

        var tag = WindowsNative.Control(handle, queryTag, new byte[4], 4);
        if (tag is not { Length: 4 } || BinaryPrimitives.ReadUInt32LittleEndian(tag) == 0)
        {
            return null;
        }

        var query = new byte[12];
        tag.CopyTo(query, 0); // BatteryTag @0, InformationLevel 0 (BatteryInformation) @4, AtRate @8
        return WindowsNative.Control(handle, queryInformation, query, 36) is { } information ? ParseBatteryInformation(information) : null;
    }

    /// <summary>The adapter's memory from its driver key: the QWORD qwMemorySize, else the DWORD MemorySize (as number or as bytes).</summary>
    private static long? MemoryOf(RegistryKey? driverKey)
    {
        foreach (var name in new[] { "HardwareInformation.qwMemorySize", "HardwareInformation.MemorySize" })
        {
            var bytes = driverKey?.GetValue(name) switch
            {
                long value => value,
                int value => (uint)value,
                byte[] { Length: >= 8 } data => BinaryPrimitives.ReadInt64LittleEndian(data),
                byte[] { Length: >= 4 } data => BinaryPrimitives.ReadUInt32LittleEndian(data),
                _ => 0L,
            };
            if (bytes > 0)
            {
                return bytes;
            }
        }

        return null;
    }
}
