using System.Runtime.Versioning;
using System.Text;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// IORegistry helpers. <see cref="ForEachService"/> releases every entry after the callback, so callers cannot leak io_object_t handles; the
/// helpers that return managed values release the CF objects they copied.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class IORegistry
{
    /// <summary>Calls <paramref name="visit"/> for every service of the class <paramref name="className"/> (subclasses included).</summary>
    public static void ForEachService(string className, Action<uint> visit)
    {
        var matching = MacNative.IOServiceMatching(className);
        if (matching == 0)
        {
            return;
        }

        uint iterator;
        if (MacNative.IOServiceGetMatchingServices(MacNative.MainPortDefault, matching, &iterator) != MacNative.Success)
        {
            return;
        }

        try
        {
            for (var entry = MacNative.IOIteratorNext(iterator); entry != 0; entry = MacNative.IOIteratorNext(iterator))
            {
                try
                {
                    visit(entry);
                }
                finally
                {
                    MacNative.IOObjectRelease(entry);
                }
            }
        }
        finally
        {
            MacNative.IOObjectRelease(iterator);
        }
    }

    /// <summary>The first service of a class, or 0 (release it with IOObjectRelease).</summary>
    public static uint FirstService(string className)
    {
        var matching = MacNative.IOServiceMatching(className);
        return matching == 0 ? 0 : MacNative.IOServiceGetMatchingService(MacNative.MainPortDefault, matching);
    }

    public static string Name(uint entry)
    {
        var buffer = stackalloc byte[128];
        return MacNative.IORegistryEntryGetName(entry, buffer) == MacNative.Success ? CString(buffer, 128) : "";
    }

    public static string ClassName(uint entry)
    {
        var buffer = stackalloc byte[128];
        return MacNative.IOObjectGetClass(entry, buffer) == MacNative.Success ? CString(buffer, 128) : "";
    }

    /// <summary>A copy of one property (release it), or 0. Copying a single property is much cheaper than all of them.</summary>
    public static nint CopyProperty(uint entry, string key)
    {
        var cfKey = CoreFoundation.CreateString(key);
        try
        {
            return MacNative.IORegistryEntryCreateCFProperty(entry, cfKey, 0, 0);
        }
        finally
        {
            CoreFoundation.Release(cfKey);
        }
    }

    /// <summary>A copy of all properties (release it), or 0.</summary>
    public static nint CopyProperties(uint entry)
    {
        nint properties = 0;
        return MacNative.IORegistryEntryCreateCFProperties(entry, &properties, 0, 0) == MacNative.Success ? properties : 0;
    }

    /// <summary>
    /// Searches <paramref name="key"/> on the entry and then its children (<paramref name="parents"/> = false) or its providers (true) in the
    /// IOService plane. Returns a copy (release it) or 0.
    /// </summary>
    public static nint SearchProperty(uint entry, string key, bool parents)
    {
        var options = MacNative.RegistryIterateRecursively | (parents ? MacNative.RegistryIterateParents : 0);
        var cfKey = CoreFoundation.CreateString(key);
        try
        {
            return MacNative.IORegistryEntrySearchCFProperty(entry, "IOService", cfKey, 0, options);
        }
        finally
        {
            CoreFoundation.Release(cfKey);
        }
    }

    public static string? PropertyText(uint entry, string key) => WithProperty(entry, key, CoreFoundation.ToTextOrDataText);

    public static long? PropertyLong(uint entry, string key) => WithProperty(entry, key, value => CoreFoundation.ToLong(value));

    public static bool? PropertyBool(uint entry, string key) => WithProperty(entry, key, value => CoreFoundation.ToBool(value));

    /// <summary>Copies one property, converts it and releases the copy.</summary>
    public static T? WithProperty<T>(uint entry, string key, Func<nint, T?> convert)
    {
        var value = CopyProperty(entry, key);
        try
        {
            return value == 0 ? default : convert(value);
        }
        finally
        {
            CoreFoundation.Release(value);
        }
    }

    private static string CString(byte* buffer, int capacity)
    {
        var span = new ReadOnlySpan<byte>(buffer, capacity);
        var end = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? span : span[..end]);
    }
}
