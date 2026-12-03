using System.Runtime.Versioning;
using System.Text;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// CoreFoundation helpers: create and read strings, numbers, booleans, data, look up dictionary values by a .NET string key. Every reader checks
/// the CFTypeID first, so a property of an unexpected type yields null instead of garbage. Values read out of a dictionary or an array are
/// borrowed (Get rule): never released; only what a Create or Copy function returned is released.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class CoreFoundation
{
    private static readonly Lazy<nuint> StringTypeId = new(() => MacNative.CFStringGetTypeID());
    private static readonly Lazy<nuint> NumberTypeId = new(() => MacNative.CFNumberGetTypeID());
    private static readonly Lazy<nuint> BooleanTypeId = new(() => MacNative.CFBooleanGetTypeID());
    private static readonly Lazy<nuint> DictionaryTypeId = new(() => MacNative.CFDictionaryGetTypeID());
    private static readonly Lazy<nuint> ArrayTypeId = new(() => MacNative.CFArrayGetTypeID());
    private static readonly Lazy<nuint> DataTypeId = new(() => MacNative.CFDataGetTypeID());

    /// <summary>CFRelease that accepts 0.</summary>
    public static void Release(nint obj)
    {
        if (obj != 0)
        {
            MacNative.CFRelease(obj);
        }
    }

    /// <summary>A new CFString (release it).</summary>
    public static nint CreateString(string value) => MacNative.CFStringCreateWithCString(0, value, MacNative.StringEncodingUtf8);

    /// <summary>A new CFNumber (release it).</summary>
    public static nint CreateNumber(int value) => MacNative.CFNumberCreate(0, MacNative.NumberSInt32Type, &value);

    /// <summary>A new, empty CFMutableDictionary that retains its keys and values (release it), or 0.</summary>
    public static nint CreateMutableDictionary()
    {
        var keyCallBacks = MacNative.DataExport(MacNative.CoreFoundationLibrary, "kCFTypeDictionaryKeyCallBacks");
        var valueCallBacks = MacNative.DataExport(MacNative.CoreFoundationLibrary, "kCFTypeDictionaryValueCallBacks");
        if (keyCallBacks == 0 || valueCallBacks == 0)
        {
            return 0;
        }

        return MacNative.CFDictionaryCreateMutable(0, 0, keyCallBacks, valueCallBacks);
    }

    /// <summary>Sets <paramref name="key"/> = <paramref name="value"/> (the dictionary retains both; the caller still releases its own value).</summary>
    public static void SetValue(nint dictionary, string key, nint value)
    {
        var cfKey = CreateString(key);
        try
        {
            MacNative.CFDictionarySetValue(dictionary, cfKey, value);
        }
        finally
        {
            Release(cfKey);
        }
    }

    public static bool IsString(nint obj) => obj != 0 && MacNative.CFGetTypeID(obj) == StringTypeId.Value;

    public static bool IsNumber(nint obj) => obj != 0 && MacNative.CFGetTypeID(obj) == NumberTypeId.Value;

    public static bool IsBoolean(nint obj) => obj != 0 && MacNative.CFGetTypeID(obj) == BooleanTypeId.Value;

    public static bool IsDictionary(nint obj) => obj != 0 && MacNative.CFGetTypeID(obj) == DictionaryTypeId.Value;

    public static bool IsArray(nint obj) => obj != 0 && MacNative.CFGetTypeID(obj) == ArrayTypeId.Value;

    public static bool IsData(nint obj) => obj != 0 && MacNative.CFGetTypeID(obj) == DataTypeId.Value;

    /// <summary>The text of a CFString, or null for 0 or another type.</summary>
    public static string? ToText(nint cfString)
    {
        if (!IsString(cfString))
        {
            return null;
        }

        var length = MacNative.CFStringGetLength(cfString);
        var size = MacNative.CFStringGetMaximumSizeForEncoding(length, MacNative.StringEncodingUtf8) + 1;
        if (size <= 0 || size > 1 << 20)
        {
            return null;
        }

        Span<byte> buffer = size <= 512 ? stackalloc byte[(int)size] : new byte[(int)size];
        fixed (byte* pointer = buffer)
        {
            if (MacNative.CFStringGetCString(cfString, pointer, size, MacNative.StringEncodingUtf8) == 0)
            {
                return null;
            }
        }

        var end = buffer.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? buffer : buffer[..end]);
    }

    /// <summary>A CFNumber as a double (integers convert exactly up to 2^53), or null.</summary>
    public static double? ToDouble(nint number)
    {
        if (!IsNumber(number))
        {
            return null;
        }

        // false only says the conversion was lossy (a 64-bit integer beyond 2^53): the value is still the nearest double
        double value = 0;
        MacNative.CFNumberGetValue(number, MacNative.NumberDoubleType, &value);
        return double.IsFinite(value) ? value : null;
    }

    /// <summary>A CFNumber as a long (floats are truncated), or null.</summary>
    public static long? ToLong(nint number)
    {
        if (!IsNumber(number))
        {
            return null;
        }

        if (MacNative.CFNumberIsFloatType(number) != 0)
        {
            return ToDouble(number) is { } floating && double.IsFinite(floating) ? (long)floating : null;
        }

        long value = 0;
        MacNative.CFNumberGetValue(number, MacNative.NumberSInt64Type, &value);
        return value;
    }

    /// <summary>A CFBoolean (or a CFNumber 0/1, as some drivers publish), or null.</summary>
    public static bool? ToBool(nint obj)
    {
        if (IsBoolean(obj))
        {
            return MacNative.CFBooleanGetValue(obj) != 0;
        }

        return IsNumber(obj) ? ToLong(obj) != 0 : null;
    }

    /// <summary>The bytes of a CFData, or null.</summary>
    public static byte[]? ToBytes(nint data)
    {
        if (!IsData(data))
        {
            return null;
        }

        var length = (int)MacNative.CFDataGetLength(data);
        var pointer = MacNative.CFDataGetBytePtr(data);
        if (length <= 0 || pointer == null)
        {
            return [];
        }

        return new ReadOnlySpan<byte>(pointer, length).ToArray();
    }

    /// <summary>A CFData holding a C string (IORegistry "model", "cluster-type" …) as text, or a CFString itself; null otherwise.</summary>
    public static string? ToTextOrDataText(nint obj)
    {
        if (IsString(obj))
        {
            return ToText(obj);
        }

        var bytes = ToBytes(obj);
        if (bytes is null)
        {
            return null;
        }

        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, end < 0 ? bytes.Length : end).Trim();
    }

    /// <summary>The borrowed value for <paramref name="key"/> (0 when missing or not a dictionary). Never released.</summary>
    public static nint GetValue(nint dictionary, string key)
    {
        if (!IsDictionary(dictionary))
        {
            return 0;
        }

        var cfKey = CreateString(key);
        try
        {
            return MacNative.CFDictionaryGetValue(dictionary, cfKey);
        }
        finally
        {
            Release(cfKey);
        }
    }

    public static string? GetText(nint dictionary, string key) => ToTextOrDataText(GetValue(dictionary, key));

    public static long? GetLong(nint dictionary, string key) => ToLong(GetValue(dictionary, key));

    public static byte[]? GetBytes(nint dictionary, string key) => ToBytes(GetValue(dictionary, key));

    /// <summary>The borrowed elements of a CFArray (empty for 0 or another type).</summary>
    public static nint[] ArrayItems(nint array)
    {
        if (!IsArray(array))
        {
            return [];
        }

        var count = (int)MacNative.CFArrayGetCount(array);
        var items = new nint[Math.Max(0, count)];
        for (var index = 0; index < items.Length; index++)
        {
            items[index] = MacNative.CFArrayGetValueAtIndex(array, index);
        }

        return items;
    }

    /// <summary>Every numeric entry of a dictionary (PerformanceStatistics …) by key; booleans count as 0/1, other types are left out.</summary>
    public static Dictionary<string, double> NumbersOf(nint dictionary)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!IsDictionary(dictionary))
        {
            return result;
        }

        var count = (int)MacNative.CFDictionaryGetCount(dictionary);
        if (count <= 0 || count > 10_000)
        {
            return result;
        }

        var keys = new nint[count];
        var values = new nint[count];
        fixed (nint* keyPointer = keys)
        fixed (nint* valuePointer = values)
        {
            MacNative.CFDictionaryGetKeysAndValues(dictionary, keyPointer, valuePointer);
        }

        for (var index = 0; index < count; index++)
        {
            var key = ToText(keys[index]);
            var value = ToDouble(values[index]);
            if (key is not null && value is { } number && double.IsFinite(number))
            {
                result[key] = number;
            }
        }

        return result;
    }
}
