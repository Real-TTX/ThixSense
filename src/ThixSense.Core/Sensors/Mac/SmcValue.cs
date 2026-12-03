using System.Buffers.Binary;
using System.Text;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The decoding of SMC keys and values (pure: no native call, tested on every system). Keys and data types are FourCCs, four ASCII characters
/// packed big-endian into a UInt32 ("TC0P" = 0x54433050). Integer and fixed-point types are big-endian; "flt " and "ioft" are little-endian
/// (Apple Silicon, also some keys of T2 Intel Macs).
/// </summary>
internal static class SmcValue
{
    /// <summary>"TC0P" → 0x54433050. The key has exactly 4 ASCII characters (trailing spaces count: "FS! ", "ui8 ").</summary>
    public static uint ToFourCc(string text)
    {
        if (text.Length != 4)
        {
            throw new ArgumentException("An SMC key has 4 characters.", nameof(text));
        }

        return (uint)text[0] << 24 | (uint)text[1] << 16 | (uint)text[2] << 8 | text[3];
    }

    /// <summary>0x54433050 → "TC0P" (bytes that are not printable become '?').</summary>
    public static string FromFourCc(uint value)
    {
        Span<char> characters = stackalloc char[4];
        for (var index = 0; index < 4; index++)
        {
            var character = (char)(value >> (24 - 8 * index) & 0xFF);
            characters[index] = character is >= ' ' and <= '~' ? character : '?';
        }

        return new string(characters);
    }

    /// <summary>
    /// Decodes a numeric SMC value of the 4-character <paramref name="dataType"/> ("sp78", "fpe2", "flt ", "ui16" …). fpXY / spXY: unsigned / signed
    /// 16-bit big-endian fixed point with Y (a hex digit) fraction bits – sp78 = raw / 256, fpe2 = raw / 4, fp88 = raw / 256, sp1e = raw / 16384,
    /// spf0 = raw. "ioft": a little-endian Int64 / 65536. False for text types, unknown types and too few bytes.
    /// </summary>
    public static bool TryDecode(string dataType, ReadOnlySpan<byte> bytes, out double value)
    {
        value = 0;
        var size = SizeOf(dataType);
        if (size > 0 && bytes.Length < size)
        {
            return false;
        }

        switch (dataType)
        {
            case "flt ":
                value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
                return double.IsFinite(value);
            case "ioft":
                value = BinaryPrimitives.ReadInt64LittleEndian(bytes) / 65536.0;
                return true;
            case "ui8 ":
            case "flag":
                value = bytes[0];
                return true;
            case "si8 ":
                value = (sbyte)bytes[0];
                return true;
            case "ui16":
                value = BinaryPrimitives.ReadUInt16BigEndian(bytes);
                return true;
            case "si16":
                value = BinaryPrimitives.ReadInt16BigEndian(bytes);
                return true;
            case "ui32":
            case "hex_":
                value = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                return true;
            case "si32":
                value = BinaryPrimitives.ReadInt32BigEndian(bytes);
                return true;
            case "ui64":
                value = BinaryPrimitives.ReadUInt64BigEndian(bytes);
                return true;
            case "pwm ":
                value = BinaryPrimitives.ReadUInt16BigEndian(bytes) * 100.0 / 65536.0;
                return true;
            default:
                return TryDecodeFixedPoint(dataType, bytes, out value);
        }
    }

    /// <summary>Text types: "{fds" (fan descriptor: the name is bytes 4..15), "ch8*" (ASCII). Null for other types or an empty text.</summary>
    public static string? TryDecodeText(string dataType, ReadOnlySpan<byte> bytes)
    {
        var text = dataType switch
        {
            "{fds" when bytes.Length >= 16 => bytes[4..16],
            "ch8*" => bytes,
            _ => ReadOnlySpan<byte>.Empty,
        };
        if (text.IsEmpty)
        {
            return null;
        }

        var end = text.IndexOf((byte)0);
        var result = Encoding.ASCII.GetString(end < 0 ? text : text[..end]).Trim();
        return result.Length == 0 ? null : result;
    }

    /// <summary>The bytes a numeric type needs (0 = checked by the fixed-point rule).</summary>
    private static int SizeOf(string dataType) => dataType switch
    {
        "ui8 " or "si8 " or "flag" => 1,
        "ui16" or "si16" or "pwm " => 2,
        "flt " or "ui32" or "si32" or "hex_" => 4,
        "ui64" or "ioft" => 8,
        _ => 0,
    };

    private static bool TryDecodeFixedPoint(string dataType, ReadOnlySpan<byte> bytes, out double value)
    {
        value = 0;
        if (dataType.Length != 4 || bytes.Length < 2)
        {
            return false;
        }

        var signed = dataType.StartsWith("sp", StringComparison.Ordinal);
        if (!signed && !dataType.StartsWith("fp", StringComparison.Ordinal))
        {
            return false;
        }

        var integerBits = HexDigit(dataType[2]);
        var fractionBits = HexDigit(dataType[3]);
        if (integerBits < 0 || fractionBits < 0 || integerBits + fractionBits + (signed ? 1 : 0) != 16)
        {
            return false;
        }

        var raw = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        value = (signed ? (short)raw : raw) / (double)(1 << fractionBits);
        return true;
    }

    private static int HexDigit(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        >= 'A' and <= 'F' => character - 'A' + 10,
        _ => -1,
    };
}
