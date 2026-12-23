using System.Buffers.Binary;
using System.Text;
using static ThixSense.Core.SystemInfo.Windows.WindowsSummaryMapping;

namespace ThixSense.Core.SystemInfo.Windows;

/// <summary>A memory module of the SMBIOS table (type 17) – no serial number, no asset tag.</summary>
internal sealed record SmbiosMemory(string? Slot, string? Bank, long SizeBytes, int? SpeedMts, int? RatedSpeedMts, int Type, string? Manufacturer, string? PartNumber,
    int? Ranks, string? FormFactor, double? Voltage, bool? IsEcc);

/// <summary>The memory of the board: its modules, its slots (also the empty ones) and the most it takes (type 16), null when the table does not say.</summary>
internal sealed record SmbiosMemoryFacts(IReadOnlyList<SmbiosMemory> Modules, int? Slots, long? MaxBytes);

/// <summary>
/// The memory part of the SMBIOS table (DMTF DSP0134: type 16 "Physical Memory Array", type 17 "Memory Device"), read here because
/// LibreHardwareMonitor leaves out the ranks, the form factor and the widths. Pure – tested with written tables. A structure is as long as its
/// firmware's SMBIOS version: a field beyond its end is unknown, a broken table ends the reading.
/// </summary>
internal static class SmbiosMemoryTable
{
    private const int EndOfTable = 127;
    private const int SystemMemory = 3;

    public static SmbiosMemoryFacts Parse(ReadOnlySpan<byte> table)
    {
        var otherArrays = new HashSet<int>(); // flash, video and cache memory
        long maxBytes = 0;
        var devices = new List<(int Array, SmbiosMemory? Module)>();
        while (table.Length >= 4 && table[1] >= 4 && table[1] <= table.Length && table[0] != EndOfTable)
        {
            var structure = table[..table[1]];
            var strings = table[table[1]..];
            var end = strings.IndexOf("\0\0"u8);
            if (end < 0)
            {
                break;
            }

            table = strings[(end + 2)..];
            strings = strings[..end];
            if (structure[0] == 16)
            {
                if (Byte(structure, 0x05) == SystemMemory)
                {
                    maxBytes += MaxBytes(structure);
                }
                else
                {
                    otherArrays.Add(Word(structure, 0x02));
                }
            }
            else if (structure[0] == 17)
            {
                devices.Add((Word(structure, 0x04), Module(structure, strings)));
            }
        }

        var slots = devices.Where(device => !otherArrays.Contains(device.Array)).Select(device => device.Module).ToList();
        return new SmbiosMemoryFacts(slots.OfType<SmbiosMemory>().ToList(), slots.Count > 0 ? slots.Count : null, maxBytes > 0 ? maxBytes : null);
    }

    /// <summary>A module, or null for an empty slot (and one whose size the firmware does not know).</summary>
    private static SmbiosMemory? Module(ReadOnlySpan<byte> structure, ReadOnlySpan<byte> strings)
    {
        var size = Size(structure);
        if (size <= 0)
        {
            return null;
        }

        var rated = Speed(structure, 0x15, 0x54);
        var totalWidth = Word(structure, 0x08);
        var dataWidth = Word(structure, 0x0A);
        var ranks = Byte(structure, 0x1B) & 0x0F;
        var millivolts = Word(structure, 0x26);
        return new SmbiosMemory(
            Clean(Text(strings, Byte(structure, 0x10))),
            Clean(Text(strings, Byte(structure, 0x11))),
            size,
            Speed(structure, 0x20, 0x58) ?? rated,
            rated,
            Byte(structure, 0x12),
            Clean(Text(strings, Byte(structure, 0x17))) ?? MemoryVendors.Name(Byte(structure, 0x2C), Byte(structure, 0x2D)),
            Clean(Text(strings, Byte(structure, 0x1A))),
            ranks > 0 ? ranks : null,
            FormFactorName(Byte(structure, 0x0E)),
            millivolts > 0 ? millivolts / 1000d : null,
            totalWidth is 0 or 0xFFFF || dataWidth is 0 or 0xFFFF ? null : totalWidth > dataWidth);
    }

    /// <summary>The size in MB (bit 15: KB); 0x7FFF = in the extended field; 0 = empty, 0xFFFF = unknown.</summary>
    private static long Size(ReadOnlySpan<byte> structure) => Word(structure, 0x0C) switch
    {
        0 or 0xFFFF => 0,
        0x7FFF => (DWord(structure, 0x1C) & 0x7FFFFFFF) << 20,
        var kilobytes when (kilobytes & 0x8000) != 0 => (kilobytes & 0x7FFFL) << 10,
        var megabytes => (long)megabytes << 20,
    };

    /// <summary>A speed in MT/s; 0xFFFF = in the extended field.</summary>
    private static int? Speed(ReadOnlySpan<byte> structure, int offset, int extendedOffset)
    {
        var speed = (long)Word(structure, offset);
        if (speed == 0xFFFF)
        {
            speed = DWord(structure, extendedOffset) & 0x7FFFFFFF;
        }

        return speed > 0 ? (int)speed : null;
    }

    /// <summary>The most an array takes, in KB; 0x80000000 = in the extended field, in bytes.</summary>
    private static long MaxBytes(ReadOnlySpan<byte> structure)
    {
        var kilobytes = DWord(structure, 0x07);
        if (kilobytes != 0x80000000)
        {
            return kilobytes << 10;
        }

        return structure.Length >= 0x17 ? Math.Max(BinaryPrimitives.ReadInt64LittleEndian(structure[0x0F..]), 0) : 0;
    }

    private static int Byte(ReadOnlySpan<byte> structure, int offset) => offset < structure.Length ? structure[offset] : 0;

    private static int Word(ReadOnlySpan<byte> structure, int offset) =>
        offset + 2 <= structure.Length ? BinaryPrimitives.ReadUInt16LittleEndian(structure[offset..]) : 0;

    private static long DWord(ReadOnlySpan<byte> structure, int offset) =>
        offset + 4 <= structure.Length ? BinaryPrimitives.ReadUInt32LittleEndian(structure[offset..]) : 0;

    /// <summary>The string of a number (from 1; 0 = none) behind a structure.</summary>
    private static string? Text(ReadOnlySpan<byte> strings, int number)
    {
        for (var current = 1; number > 0; current++)
        {
            var end = strings.IndexOf((byte)0);
            if (current == number)
            {
                return Encoding.Latin1.GetString(end < 0 ? strings : strings[..end]);
            }

            if (end < 0)
            {
                break;
            }

            strings = strings[(end + 1)..];
        }

        return null;
    }
}
