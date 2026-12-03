using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The counters of one physical disk since boot (bytes and busy time in ns).</summary>
internal readonly record struct DiskCounters(string BsdName, string Model, bool IsInternal, ulong BytesRead, ulong BytesWritten, ulong ReadTimeNanoseconds,
    ulong WriteTimeNanoseconds)
{
    /// <summary>The time the disk was busy reading or writing (ns): the activity is its growth per second.</summary>
    public ulong BusyNanoseconds => unchecked(ReadTimeNanoseconds + WriteTimeNanoseconds);
}

/// <summary>
/// Disk activity from the "Statistics" dictionary of every IOBlockStorageDriver (what iostat and Activity Monitor read; no rights): "Bytes (Read)",
/// "Bytes (Write)", "Total Time (Read)", "Total Time (Write)" (ns). Disk images are left out: their traffic is counted again on the disk that holds
/// the image ("Device Characteristics" → "Product Name" = "Disk Image" of a provider). The BSD name ("disk0") is on the IOMedia child; the model in
/// the provider's "Device Characteristics" → "Product Name"; internal or external in "Protocol Characteristics" → "Physical Interconnect Location".
/// </summary>
[SupportedOSPlatform("macos")]
internal static class DiskCounterReader
{
    public static List<DiskCounters> ReadAll()
    {
        var result = new List<DiskCounters>();
        IORegistry.ForEachService("IOBlockStorageDriver", driver =>
        {
            var characteristics = IORegistry.SearchProperty(driver, "Device Characteristics", parents: true);
            var protocol = IORegistry.SearchProperty(driver, "Protocol Characteristics", parents: true);
            var statistics = IORegistry.CopyProperty(driver, "Statistics");
            var bsdName = IORegistry.SearchProperty(driver, "BSD Name", parents: false);
            try
            {
                var product = (CoreFoundation.GetText(characteristics, "Product Name") ?? "").Trim();
                var name = CoreFoundation.ToText(bsdName) ?? "";
                if (product == "Disk Image" || name.Length == 0 || !CoreFoundation.IsDictionary(statistics))
                {
                    return;
                }

                var location = CoreFoundation.GetText(protocol, "Physical Interconnect Location") ?? "";
                result.Add(new DiskCounters(name, product, location == "Internal", Unsigned(statistics, "Bytes (Read)"), Unsigned(statistics, "Bytes (Write)"),
                    Unsigned(statistics, "Total Time (Read)"), Unsigned(statistics, "Total Time (Write)")));
            }
            finally
            {
                CoreFoundation.Release(characteristics);
                CoreFoundation.Release(protocol);
                CoreFoundation.Release(statistics);
                CoreFoundation.Release(bsdName);
            }
        });

        return result;
    }

    private static ulong Unsigned(nint dictionary, string key) => CoreFoundation.GetLong(dictionary, key) is { } value and >= 0 ? (ulong)value : 0;
}
