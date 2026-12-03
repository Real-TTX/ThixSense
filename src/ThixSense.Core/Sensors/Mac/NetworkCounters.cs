using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The 64-bit byte counters of one network interface since it came up.</summary>
internal readonly record struct InterfaceCounters(string Name, int Index, byte Type, bool IsUp, ulong BytesReceived, ulong BytesSent,
    ulong LinkSpeedBitsPerSecond);

/// <summary>
/// The byte counters of every network interface from sysctl net.link.generic (IFMIB_IFDATA: struct ifmibdata with if_data64) – what
/// "netstat -ib" shows, no rights. NOT getifaddrs (struct if_data: 32-bit counters that wrap at 4 GiB) and not NET_RT_IFLIST2: on macOS 27 both
/// give the counters cut to 32 bits and rounded down to 1 KiB (macmon #129).
/// </summary>
internal static class NetworkCounters
{
    /// <summary>IFT_ETHER: Ethernet and Wi-Fi (also awdl, llw, vmenet, anpi).</summary>
    public const byte TypeEthernet = 0x06;

    /// <summary>Where if_data64 starts in struct ifmibdata (it sits inside #pragma pack(4)).</summary>
    public const int DataOffset = 52;

    private const int CtlNet = 4;
    private const int PfLink = 18;
    private const int NetLinkGeneric = 0;
    private const int IfMibSystem = 1;
    private const int IfMibIfCount = 1;
    private const int IfMibIfData = 2;
    private const int IfDataGeneral = 1;
    private const uint FlagUp = 0x1;
    private const uint FlagLoopback = 0x8;
    private const uint FlagRunning = 0x40;

    /// <summary>Every interface except the loopback (index 1..if_count; gaps are skipped).</summary>
    [SupportedOSPlatform("macos")]
    public static unsafe List<InterfaceCounters> ReadAll()
    {
        var result = new List<InterfaceCounters>();
        var countName = stackalloc int[] { CtlNet, PfLink, NetLinkGeneric, IfMibSystem, IfMibIfCount };
        var count = 0;
        var countLength = (nuint)sizeof(int);
        if (MacNative.sysctl(countName, 5, &count, &countLength, null, 0) != 0 || count <= 0)
        {
            return result;
        }

        var buffer = stackalloc byte[512];
        var dataName = stackalloc int[6];
        for (var index = 1; index <= count && index < 4096; index++)
        {
            dataName[0] = CtlNet;
            dataName[1] = PfLink;
            dataName[2] = NetLinkGeneric;
            dataName[3] = IfMibIfData;
            dataName[4] = index;
            dataName[5] = IfDataGeneral;
            var length = (nuint)512;
            if (MacNative.sysctl(dataName, 6, buffer, &length, null, 0) != 0)
            {
                continue;
            }

            if (Parse(new ReadOnlySpan<byte>(buffer, (int)Math.Min(length, 512)), index) is { } counters)
            {
                result.Add(counters);
            }
        }

        return result;
    }

    /// <summary>
    /// One struct ifmibdata (net/if_mib.h, net/if_var.h): ifmd_name[16] 0, ifmd_flags 20, ifmd_data 52 with ifi_type +0, ifi_baudrate +16,
    /// ifi_ibytes +64, ifi_obytes +72 (all little-endian). Null when too short or the loopback.
    /// </summary>
    public static InterfaceCounters? Parse(ReadOnlySpan<byte> data, int index)
    {
        if (data.Length < DataOffset + 80)
        {
            return null;
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
        if ((flags & FlagLoopback) != 0)
        {
            return null;
        }

        var nameBytes = data[..16];
        var end = nameBytes.IndexOf((byte)0);
        return new InterfaceCounters(
            Encoding.ASCII.GetString(end < 0 ? nameBytes : nameBytes[..end]),
            index,
            data[DataOffset],
            (flags & (FlagUp | FlagRunning)) == (FlagUp | FlagRunning),
            BinaryPrimitives.ReadUInt64LittleEndian(data[(DataOffset + 64)..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[(DataOffset + 72)..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[(DataOffset + 16)..]));
    }

    /// <summary>
    /// The interfaces a hardware monitor shows: "enN" of type Ethernet (Wi-Fi, Ethernet, USB and Thunderbolt adapters). Left out: awdl0/llw0
    /// (AirDrop), anpiN, apN, bridgeN, utunN, vmenetN (a VM's traffic, counted again on the uplink) and lo0.
    /// </summary>
    public static bool IsShown(InterfaceCounters counters) =>
        counters.Type == TypeEthernet && counters.Name.Length > 2 && counters.Name.StartsWith("en", StringComparison.Ordinal)
        && counters.Name[2..].All(char.IsAsciiDigit);
}
