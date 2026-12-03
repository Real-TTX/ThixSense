using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ThixSense.Core.Sensors.Windows.Native;

/// <summary>One row of GetIfTable2 (only what ThixSense needs; no MAC address).</summary>
internal sealed record NetworkInterfaceRow(Guid Id, int Index, string Alias, string Description, int Type, int PhysicalMedium, byte Flags,
    int OperStatus, long ReceiveLinkSpeed)
{
    /// <summary>A real adapter (a network card, Wi-Fi), not a filter instance (QoS, WFP), a virtual switch, a WAN miniport or the kernel debugger.</summary>
    public bool IsHardware => (Flags & 0x1) != 0 && (Flags & 0x2) == 0;

    public bool IsUp => OperStatus == 1;
}

/// <summary>
/// The network adapters without rights (research §3.4): GetIfTable2 says which adapters are hardware (InterfaceAndOperStatusFlags:
/// HardwareInterface, FilterInterface) – LibreHardwareMonitor lists every interface, 31 on the test machine, ThixSense shows the real ones.
/// GetBestInterface names the adapter of the default route (the network role).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class NetworkInterfaces
{
    /// <summary>MIB_IF_ROW2 on x64.</summary>
    private const int RowSize = 1352;

    public static IReadOnlyList<NetworkInterfaceRow> Read()
    {
        if (WindowsNative.GetIfTable2(out var table) != 0 || table == 0)
        {
            return [];
        }

        try
        {
            var count = Marshal.ReadInt32(table);
            var rows = new List<NetworkInterfaceRow>(count);
            var buffer = new byte[RowSize];
            for (var index = 0; index < count; index++)
            {
                Marshal.Copy(table + 8 + index * RowSize, buffer, 0, RowSize);
                rows.Add(ParseRow(buffer));
            }

            return rows;
        }
        finally
        {
            WindowsNative.FreeMibTable(table);
        }
    }

    /// <summary>
    /// MIB_IF_ROW2: InterfaceIndex @8, InterfaceGuid @12, Alias wchar[257] @28, Description wchar[257] @542, Type @1128, PhysicalMediumType @1140,
    /// InterfaceAndOperStatusFlags @1152, OperStatus @1156, ReceiveLinkSpeed @1200 (bit/s).
    /// </summary>
    public static NetworkInterfaceRow ParseRow(ReadOnlySpan<byte> row) => new(
        new Guid(row.Slice(12, 16)),
        BinaryPrimitives.ReadInt32LittleEndian(row[8..]),
        ReadText(row.Slice(28, 514)),
        ReadText(row.Slice(542, 514)),
        BinaryPrimitives.ReadInt32LittleEndian(row[1128..]),
        BinaryPrimitives.ReadInt32LittleEndian(row[1140..]),
        row[1152],
        BinaryPrimitives.ReadInt32LittleEndian(row[1156..]),
        BinaryPrimitives.ReadInt64LittleEndian(row[1200..]));

    /// <summary>The adapter of the default route (GetBestInterface towards a public address – nothing is sent), null when offline.</summary>
    public static Guid? PrimaryAdapter(IReadOnlyList<NetworkInterfaceRow> rows)
    {
        // 1.1.1.1 in network byte order as the DWORD GetBestInterface expects
        const uint destination = 0x01010101;
        if (WindowsNative.GetBestInterface(destination, out var index) != 0)
        {
            return rows.FirstOrDefault(row => row.IsHardware && row.IsUp)?.Id;
        }

        return rows.FirstOrDefault(row => row.Index == index)?.Id ?? rows.FirstOrDefault(row => row.IsHardware && row.IsUp)?.Id;
    }

    private static string ReadText(ReadOnlySpan<byte> utf16)
    {
        var text = Encoding.Unicode.GetString(utf16);
        var end = text.IndexOf('\0', StringComparison.Ordinal);
        return (end < 0 ? text : text[..end]).Trim();
    }
}
