using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ThixSense.Core.Sensors.Windows.Native;

/// <summary>
/// The Windows functions the sensors and the system summary call – all of them work without administrator rights (research §3, §6).
/// Source-generated (LibraryImport, trim-safe); structures are read from byte buffers at the offsets of the x64 layout (no marshalled structs).
/// </summary>
internal static unsafe partial class WindowsNative
{
    public const uint FileShareReadWrite = 0x1 | 0x2;
    public const uint OpenExisting = 3;
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;

    // ---- kernel32 -------------------------------------------------------------------------------------------------------------

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle handle, uint code, byte* input, int inputSize, byte* output, int outputSize,
        out int returned, nint overlapped);

    /// <summary>One IOCTL: the output (cut to what came back) or null when the device refused it.</summary>
    public static byte[]? Control(SafeFileHandle handle, uint code, ReadOnlySpan<byte> input, int outputSize)
    {
        var output = new byte[outputSize];
        fixed (byte* inputPointer = input)
        fixed (byte* outputPointer = output)
        {
            if (!DeviceIoControl(handle, code, input.IsEmpty ? null : inputPointer, input.Length, outputPointer, output.Length, out var returned, 0))
            {
                return null;
            }

            return returned == output.Length ? output : output.AsSpan(0, Math.Max(returned, 0)).ToArray();
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDevicePowerState", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDevicePowerStateNative(SafeFileHandle device, [MarshalAs(UnmanagedType.Bool)] out bool isOn);

    /// <summary>Whether Windows has the device powered up (a disk spun down by the power plan: false); null when it does not say.</summary>
    public static bool? DevicePowerState(SafeFileHandle device) => GetDevicePowerStateNative(device, out var isOn) ? isOn : null;

    /// <summary>An IOCTL whose input and output share one buffer (the NVMe log query).</summary>
    public static bool ControlInPlace(SafeFileHandle handle, uint code, byte[] buffer)
    {
        fixed (byte* pointer = buffer)
        {
            return DeviceIoControl(handle, code, pointer, buffer.Length, pointer, buffer.Length, out _, 0);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformationEx(int relationship, byte* buffer, ref uint length);

    /// <summary>GetLogicalProcessorInformationEx(RelationAll) as bytes (null when it fails).</summary>
    public static byte[]? LogicalProcessorInformation()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(0xFFFF, null, ref length);
        if (length == 0)
        {
            return null;
        }

        var buffer = new byte[length];
        fixed (byte* pointer = buffer)
        {
            return GetLogicalProcessorInformationEx(0xFFFF, pointer, ref length) ? buffer.AsSpan(0, (int)length).ToArray() : null;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetSystemFirmwareTable(uint provider, uint table, byte* buffer, uint size);

    /// <summary>The SMBIOS table (provider "RSMB") without the 8 bytes Windows puts before it; empty when it fails.</summary>
    public static byte[] SmbiosTable()
    {
        const uint provider = 0x52534D42;
        const int header = 8;
        var buffer = new byte[GetSystemFirmwareTable(provider, 0, null, 0)];
        fixed (byte* pointer = buffer)
        {
            var length = buffer.Length > header ? GetSystemFirmwareTable(provider, 0, pointer, (uint)buffer.Length) : 0;
            return length > header && length <= buffer.Length ? buffer.AsSpan(header, (int)length - header).ToArray() : [];
        }
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(byte* status);

    /// <summary>SYSTEM_POWER_STATUS: ACLineStatus @0, BatteryFlag @1 (128 = no battery), BatteryLifePercent @2.</summary>
    public static byte[]? SystemPowerStatus()
    {
        var status = new byte[12];
        fixed (byte* pointer = status)
        {
            return GetSystemPowerStatus(pointer) ? status : null;
        }
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetPhysicallyInstalledSystemMemory(out ulong totalKilobytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetProcessMitigationPolicy(int policy, ref int buffer, nint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsProcessorFeaturePresent(int feature);

    // ---- pdh --------------------------------------------------------------------------------------------------------------------

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    public static partial uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint buffer);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCloseQuery(nint query);

    // ---- advapi32 (service control manager, read only) ---------------------------------------------------------------------------

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint OpenSCManager(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint OpenService(nint manager, string name, uint access);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(nint service, int level, byte* buffer, int size, out int needed);

    /// <summary>SERVICE_STATUS_PROCESS (36 bytes): dwCurrentState @4, dwProcessId @28.</summary>
    public static byte[]? QueryServiceStatus(nint service)
    {
        var status = new byte[36];
        fixed (byte* pointer = status)
        {
            return QueryServiceStatusEx(service, 0, pointer, status.Length, out _) ? status : null;
        }
    }

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseServiceHandle(nint handle);

    // ---- iphlpapi ---------------------------------------------------------------------------------------------------------------

    [LibraryImport("iphlpapi.dll")]
    public static partial uint GetIfTable2(out nint table);

    [LibraryImport("iphlpapi.dll")]
    public static partial void FreeMibTable(nint table);

    [LibraryImport("iphlpapi.dll")]
    public static partial uint GetBestInterface(uint destinationAddress, out uint interfaceIndex);

    // ---- user32 (display configuration) -----------------------------------------------------------------------------------------

    [LibraryImport("user32.dll")]
    public static partial int GetDisplayConfigBufferSizes(uint flags, out int pathCount, out int modeCount);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(uint flags, ref int pathCount, byte* paths, ref int modeCount, byte* modes, nint topology);

    /// <summary>QueryDisplayConfig into byte buffers (paths 72 bytes each, modes 64 bytes each); 0 = success.</summary>
    public static int QueryDisplayConfig(uint flags, ref int pathCount, byte[] paths, ref int modeCount, byte[] modes)
    {
        fixed (byte* pathPointer = paths)
        fixed (byte* modePointer = modes)
        {
            return QueryDisplayConfig(flags, ref pathCount, pathPointer, ref modeCount, modePointer, 0);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(byte* request);

    public static int DisplayConfigGetDeviceInfo(byte[] request)
    {
        fixed (byte* pointer = request)
        {
            return DisplayConfigGetDeviceInfo(pointer);
        }
    }

    // ---- setupapi (graphics adapters, batteries) ----------------------------------------------------------------------------------

    public const uint DigcfPresent = 0x2;
    public const uint DigcfDeviceInterface = 0x10;

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true)]
    public static partial nint SetupDiGetClassDevs(in Guid classGuid, nint enumerator, nint parent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInfo(nint set, uint index, byte* deviceInfo);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceRegistryProperty(nint set, byte* deviceInfo, uint property, out uint type, byte* buffer, uint size,
        out uint required);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstanceIdW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceInstanceId(nint set, byte* deviceInfo, char* buffer, uint size, out uint required);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInterfaces(nint set, nint deviceInfo, in Guid interfaceGuid, uint index, byte* interfaceData);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceInterfaceDetail(nint set, byte* interfaceData, byte* detail, uint size, out uint required, nint deviceInfo);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiDestroyDeviceInfoList(nint set);

    /// <summary>SP_DEVINFO_DATA (x64: 32 bytes, cbSize first) of the device at <paramref name="index"/>, or null after the last one.</summary>
    public static byte[]? EnumDevice(nint set, uint index)
    {
        var data = new byte[IntPtr.Size == 8 ? 32 : 28];
        BitConverter.TryWriteBytes(data, data.Length);
        fixed (byte* pointer = data)
        {
            return SetupDiEnumDeviceInfo(set, index, pointer) ? data : null;
        }
    }

    /// <summary>A text property of a device (SPDRP_DEVICEDESC 0, SPDRP_DRIVER 9, SPDRP_MFG 11); null when it has none.</summary>
    public static string? DeviceProperty(nint set, byte[] deviceInfo, uint property)
    {
        var buffer = new byte[1024];
        fixed (byte* infoPointer = deviceInfo)
        fixed (byte* bufferPointer = buffer)
        {
            if (!SetupDiGetDeviceRegistryProperty(set, infoPointer, property, out _, bufferPointer, (uint)buffer.Length, out var required) || required < 2)
            {
                return null;
            }

            return new string((char*)bufferPointer, 0, (int)Math.Min(required, (uint)buffer.Length) / 2).TrimEnd('\0').Trim();
        }
    }

    /// <summary>The instance id of a device ("PCI\VEN_1002&amp;DEV_164E…").</summary>
    public static string? DeviceInstanceId(nint set, byte[] deviceInfo)
    {
        var buffer = new char[512];
        fixed (byte* infoPointer = deviceInfo)
        fixed (char* bufferPointer = buffer)
        {
            return SetupDiGetDeviceInstanceId(set, infoPointer, bufferPointer, (uint)buffer.Length, out _) ? new string(bufferPointer).Trim() : null;
        }
    }

    /// <summary>The device path of the interface at <paramref name="index"/> (batteries), or null after the last one.</summary>
    public static string? DeviceInterfacePath(nint set, Guid interfaceGuid, uint index)
    {
        var data = new byte[IntPtr.Size == 8 ? 32 : 28];
        BitConverter.TryWriteBytes(data, data.Length);
        fixed (byte* dataPointer = data)
        {
            if (!SetupDiEnumDeviceInterfaces(set, 0, interfaceGuid, index, dataPointer))
            {
                return null;
            }

            var detail = new byte[2048];
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize is 8 on x64 (4 + one WCHAR, aligned), 6 on x86; the path follows at offset 4
            BitConverter.TryWriteBytes(detail, IntPtr.Size == 8 ? 8 : 6);
            fixed (byte* detailPointer = detail)
            {
                return SetupDiGetDeviceInterfaceDetail(set, dataPointer, detailPointer, (uint)detail.Length, out _, 0)
                    ? new string((char*)(detailPointer + 4))
                    : null;
            }
        }
    }
}
