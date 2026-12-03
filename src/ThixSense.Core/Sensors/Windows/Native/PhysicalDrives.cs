using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ThixSense.Core.Sensors.Windows.Native;

/// <summary>What a drive says about itself: model, Windows bus type (17 NVMe, 11 SATA, 7 USB …), whether it seeks (HDD), its size.</summary>
internal sealed record DriveIdentity(int Number, string Model, int BusType, bool? IncursSeekPenalty, long SizeBytes)
{
    public bool IsNvme => BusType == 17;

    /// <summary>LibreHardwareMonitor's kind in the hardware key: "nvme", "ssd" (no seek penalty) or "hdd".</summary>
    public string LhmKind => IsNvme ? "nvme" : IncursSeekPenalty == false ? "ssd" : "hdd";

    /// <summary>LibreHardwareMonitor's key of this drive ("/nvme/0") – the sensor service's SMART readings come under the same key.</summary>
    public string Key => $"/{LhmKind}/{Number}";
}

/// <summary>The temperatures a drive reports (StorageDeviceTemperatureProperty): the sensors in °C, the warning and critical threshold.</summary>
internal sealed record DriveTemperatures(IReadOnlyList<double> Current, double? Warning, double? Critical);

/// <summary>The NVMe SMART / health log: temperatures, spare, wear, data read and written, power cycles and hours.</summary>
internal sealed record NvmeHealth(double CompositeCelsius, int AvailableSpare, int PercentageUsed, double DataReadGb, double DataWrittenGb,
    ulong PowerCycles, ulong PowerOnHours, IReadOnlyList<double?> SensorCelsius);

/// <summary>DISK_PERFORMANCE: bytes and times since boot (times in 100 ns) – the rates and activity follow from two readings.</summary>
internal readonly record struct DiskPerformance(long BytesRead, long BytesWritten, long ReadTime, long WriteTime, long IdleTime, long QueryTime);

/// <summary>
/// The physical drives without administrator rights (research §3.2): "\\.\PhysicalDriveN" opened with access 0 (reading needs rights, IOCTLs of
/// FILE_ANY_ACCESS do not): the descriptor, the seek penalty, the temperatures, the NVMe health log, the performance counters and the size.
/// SATA SMART attributes need rights (the sensor service). The parsers are pure functions over the IOCTLs' bytes.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PhysicalDrives
{
    private const uint StorageQueryProperty = 0x002D1400;
    private const uint StorageGetDeviceNumber = 0x002D1080;
    private const uint DiskPerformanceCode = 0x00070020;
    private const uint DiskGetDriveGeometryEx = 0x000700A0;

    /// <summary>The highest drive number tried (numbers may have gaps when a drive was removed).</summary>
    private const int MaxDriveNumber = 32;

    /// <summary>The numbers of the drives that open now.</summary>
    public static IReadOnlyList<int> Numbers()
    {
        var numbers = new List<int>();
        for (var number = 0; number < MaxDriveNumber; number++)
        {
            using var handle = Open(number);
            if (handle is not null)
            {
                numbers.Add(number);
            }
        }

        return numbers;
    }

    /// <summary>A handle on the drive with access 0 (null: no such drive).</summary>
    public static SafeFileHandle? Open(int number) => OpenDevice($@"\\.\PhysicalDrive{number}");

    public static DriveIdentity? Identify(SafeFileHandle handle, int number)
    {
        var descriptor = QueryProperty(handle, 0, 1024);
        if (descriptor is null)
        {
            return null;
        }

        var (model, busType) = ParseDescriptor(descriptor);
        var seekPenalty = QueryProperty(handle, 7, 64) is { Length: > 8 } penalty ? penalty[8] != 0 : (bool?)null;
        var geometry = WindowsNative.Control(handle, DiskGetDriveGeometryEx, [], 256);
        var size = geometry is { Length: >= 32 } ? BinaryPrimitives.ReadInt64LittleEndian(geometry.AsSpan(24)) : 0;
        return new DriveIdentity(number, model, busType, seekPenalty, size);
    }

    /// <summary>Model and bus type from the descriptor (the driver answers from what it knows – no command reaches the disk); null when refused.</summary>
    public static (string Model, int BusType)? Descriptor(SafeFileHandle handle) =>
        QueryProperty(handle, 0, 1024) is { } descriptor ? ParseDescriptor(descriptor) : null;

    public static DriveTemperatures? Temperatures(SafeFileHandle handle) => QueryProperty(handle, 52, 1024) is { } data ? ParseTemperatures(data) : null;

    /// <summary>The NVMe health log (log page 2) through StorageDeviceProtocolSpecificProperty; null for other drives.</summary>
    public static NvmeHealth? Health(SafeFileHandle handle)
    {
        const int headerSize = 8;
        const int protocolDataSize = 40;
        const int logSize = 512;
        var buffer = new byte[headerSize + protocolDataSize + logSize];
        var span = buffer.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, 50); // StorageDeviceProtocolSpecificProperty
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 0); // PropertyStandardQuery
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], 3); // ProtocolTypeNvme
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], 2); // NVMeDataTypeLogPage
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 2); // NVME_LOG_PAGE_HEALTH_INFO
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], protocolDataSize); // ProtocolDataOffset
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], logSize); // ProtocolDataLength
        return WindowsNative.ControlInPlace(handle, StorageQueryProperty, buffer) ? ParseNvmeHealth(span.Slice(headerSize + protocolDataSize, logSize)) : null;
    }

    public static DiskPerformance? Performance(SafeFileHandle handle) =>
        WindowsNative.Control(handle, DiskPerformanceCode, [], 88) is { Length: >= 64 } data ? ParsePerformance(data) : null;

    /// <summary>The disk number of a volume ("C:") – IOCTL_STORAGE_GET_DEVICE_NUMBER on "\\.\C:" (null: not on one disk, or no such volume).</summary>
    public static int? DiskNumberOf(string volume)
    {
        using var handle = OpenDevice($@"\\.\{volume.TrimEnd('\\')}");
        if (handle is null)
        {
            return null;
        }

        var data = WindowsNative.Control(handle, StorageGetDeviceNumber, [], 12);
        return data is { Length: >= 8 } ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) : null;
    }

    /// <summary>The drive Windows runs from (the disk of %SystemDrive%).</summary>
    public static int? SystemDiskNumber() => DiskNumberOf(Environment.GetEnvironmentVariable("SystemDrive") is { Length: > 0 } drive ? drive : "C:");

    /// <summary>STORAGE_DEVICE_DESCRIPTOR: VendorIdOffset @12, ProductIdOffset @16, BusType @28 – "vendor product" (vendor left out when empty or "ATA").</summary>
    public static (string Model, int BusType) ParseDescriptor(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length < 32)
        {
            return ("", 0);
        }

        var vendor = ReadAnsi(descriptor, BinaryPrimitives.ReadInt32LittleEndian(descriptor[12..]));
        var product = ReadAnsi(descriptor, BinaryPrimitives.ReadInt32LittleEndian(descriptor[16..]));
        var busType = BinaryPrimitives.ReadInt32LittleEndian(descriptor[28..]);
        var model = vendor.Length == 0 || vendor is "ATA" or "NVMe" || product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)
            ? product
            : $"{vendor} {product}";
        return (model.Length > 0 ? model : "Laufwerk", busType);
    }

    /// <summary>
    /// STORAGE_TEMPERATURE_DATA_DESCRIPTOR: CriticalTemperature short @8, WarningTemperature short @10, InfoCount ushort @12, the infos from @24 (16
    /// bytes each: Index @0, Temperature short @2 in °C). Thresholds of 0 or less are "none".
    /// </summary>
    public static DriveTemperatures ParseTemperatures(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24)
        {
            return new DriveTemperatures([], null, null);
        }

        var critical = BinaryPrimitives.ReadInt16LittleEndian(data[8..]);
        var warning = BinaryPrimitives.ReadInt16LittleEndian(data[10..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        var current = new List<double>();
        for (var index = 0; index < count && 24 + index * 16 + 4 <= data.Length; index++)
        {
            var celsius = BinaryPrimitives.ReadInt16LittleEndian(data[(26 + index * 16)..]);
            if (celsius is > -100 and < 200)
            {
                current.Add(celsius);
            }
        }

        return new DriveTemperatures(current, warning > 0 ? warning : null, critical > 0 ? critical : null);
    }

    /// <summary>
    /// The NVMe health log: critical warning @0, composite temperature (K) @1, available spare @3, percentage used @5, data units read @32 and
    /// written @48 (units of 512 000 bytes, shown in GB = 2^30 bytes like LibreHardwareMonitor), power cycles @112, power-on hours @128,
    /// temperature sensors 1–8 (K, 0 = none) @200. Kelvin as whole degrees minus 273 (the convention of CrystalDiskInfo and the drives).
    /// </summary>
    public static NvmeHealth ParseNvmeHealth(ReadOnlySpan<byte> log)
    {
        const double bytesPerUnit = 512_000;
        const double bytesPerGb = 1024d * 1024 * 1024;
        var composite = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        var sensors = new List<double?>();
        for (var index = 0; index < 8; index++)
        {
            var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[(200 + index * 2)..]);
            sensors.Add(kelvin == 0 ? null : kelvin - 273);
        }

        return new NvmeHealth(composite == 0 ? double.NaN : composite - 273, log[3], log[5],
            BinaryPrimitives.ReadUInt64LittleEndian(log[32..]) * bytesPerUnit / bytesPerGb,
            BinaryPrimitives.ReadUInt64LittleEndian(log[48..]) * bytesPerUnit / bytesPerGb,
            BinaryPrimitives.ReadUInt64LittleEndian(log[112..]),
            BinaryPrimitives.ReadUInt64LittleEndian(log[128..]),
            sensors);
    }

    /// <summary>DISK_PERFORMANCE: BytesRead @0, BytesWritten @8, ReadTime @16, WriteTime @24, IdleTime @32, QueryTime @56.</summary>
    public static DiskPerformance ParsePerformance(ReadOnlySpan<byte> data) => new(
        BinaryPrimitives.ReadInt64LittleEndian(data),
        BinaryPrimitives.ReadInt64LittleEndian(data[8..]),
        BinaryPrimitives.ReadInt64LittleEndian(data[16..]),
        BinaryPrimitives.ReadInt64LittleEndian(data[24..]),
        BinaryPrimitives.ReadInt64LittleEndian(data[32..]),
        BinaryPrimitives.ReadInt64LittleEndian(data[56..]));

    /// <summary>The name of a Windows bus type for people ("NVMe", "SATA", "USB" …); null when it says nothing.</summary>
    public static string? BusTypeName(int busType) => busType switch
    {
        1 => "SCSI",
        2 => "ATAPI",
        3 => "ATA",
        4 => "IEEE 1394",
        5 => "SSA",
        6 => "Fibre Channel",
        7 => "USB",
        8 => "RAID",
        9 => "iSCSI",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        13 => "MMC",
        14 => "Virtuell",
        15 => "Dateibasiert",
        16 => "Storage Spaces",
        17 => "NVMe",
        18 => "SCM",
        19 => "UFS",
        _ => null,
    };

    private static SafeFileHandle? OpenDevice(string path)
    {
        var handle = WindowsNative.CreateFile(path, 0, WindowsNative.FileShareReadWrite, 0, WindowsNative.OpenExisting, 0, 0);
        if (!handle.IsInvalid)
        {
            return handle;
        }

        handle.Dispose();
        return null;
    }

    /// <summary>IOCTL_STORAGE_QUERY_PROPERTY with STORAGE_PROPERTY_QUERY { PropertyId, QueryType = 0 (standard) }.</summary>
    private static byte[]? QueryProperty(SafeFileHandle handle, int propertyId, int outputSize)
    {
        Span<byte> query = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, propertyId);
        return WindowsNative.Control(handle, StorageQueryProperty, query, outputSize);
    }

    private static string ReadAnsi(ReadOnlySpan<byte> buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length)
        {
            return "";
        }

        var text = buffer[offset..];
        var end = text.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? text : text[..end]).Trim();
    }
}
