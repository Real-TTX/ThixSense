using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Windows.Native;

/// <summary>
/// Windows performance counters (PDH) by their English names – this Windows may speak German ("Energiemessung", "Prozessorinformationen"),
/// PdhAddEnglishCounter does not care. Counters that do not exist on this computer are left out. Each <see cref="Collect"/> costs about 2.5 ms;
/// rates and averages need two collects before they have a value. Used only from one thread (the hub's).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PdhQuery : IDisposable
{
    private const uint FormatDouble = 0x00000200;
    private const uint FormatNoCap100 = 0x00008000;
    private const uint MoreData = 0x800007D2;

    private readonly Dictionary<string, nint> _counters = new(StringComparer.OrdinalIgnoreCase);
    private nint _query;

    private PdhQuery(nint query) => _query = query;

    /// <summary>Opens a query with the counters of <paramref name="paths"/> that exist here (null: PDH does not work at all).</summary>
    public static PdhQuery? Open(IEnumerable<string> paths)
    {
        if (WindowsNative.PdhOpenQuery(null, 0, out var handle) != 0)
        {
            return null;
        }

        var query = new PdhQuery(handle);
        foreach (var path in paths)
        {
            if (WindowsNative.PdhAddEnglishCounter(handle, path, 0, out var counter) == 0)
            {
                query._counters[path] = counter;
            }
        }

        query.Collect();
        return query;
    }

    /// <summary>Whether the counter exists on this computer.</summary>
    public bool Has(string path) => _counters.ContainsKey(path);

    public void Collect()
    {
        if (_query != 0)
        {
            WindowsNative.PdhCollectQueryData(_query);
        }
    }

    /// <summary>The instances of a counter with a valid value after the last collect ("RAPL_Package0_PKG" → 41 607, "0,5" → 4 312 …).</summary>
    public IReadOnlyList<(string Instance, double Value)> Read(string path) => Read(path, includeInvalid: false);

    /// <summary>The names of a counter's instances (also those without a valid value yet – a rate needs two collects).</summary>
    public IReadOnlyList<string> Instances(string path) => Read(path, includeInvalid: true).Select(item => item.Instance).ToList();

    private IReadOnlyList<(string Instance, double Value)> Read(string path, bool includeInvalid)
    {
        if (_query == 0 || !_counters.TryGetValue(path, out var counter))
        {
            return [];
        }

        uint size = 0;
        if (WindowsNative.PdhGetFormattedCounterArray(counter, FormatDouble | FormatNoCap100, ref size, out _, 0) != MoreData || size == 0)
        {
            return [];
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (WindowsNative.PdhGetFormattedCounterArray(counter, FormatDouble | FormatNoCap100, ref size, out var count, buffer) != 0)
            {
                return [];
            }

            // PDH_FMT_COUNTERVALUE_ITEM_W: szName (pointer) @0, CStatus @8, the double @16 (8-byte aligned) – 24 bytes per item
            const int itemSize = 24;
            const int statusOffset = 8;
            const int valueOffset = 16;
            var result = new List<(string, double)>((int)count);
            for (var index = 0; index < count; index++)
            {
                var item = buffer + index * itemSize;
                var status = (uint)Marshal.ReadInt32(item, statusOffset);
                var valid = status is 0 or 1;
                if (!valid && !includeInvalid)
                {
                    continue;
                }

                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                var value = valid ? BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, valueOffset)) : double.NaN;
                if (double.IsFinite(value) || includeInvalid)
                {
                    result.Add((name, value));
                }
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != 0)
        {
            WindowsNative.PdhCloseQuery(_query);
            _query = 0;
        }

        _counters.Clear();
    }
}
