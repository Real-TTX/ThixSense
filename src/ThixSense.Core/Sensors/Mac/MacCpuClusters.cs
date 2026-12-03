using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The CPU topology of Apple Silicon from the IORegistry (no rights).</summary>
[SupportedOSPlatform("macos")]
internal static class MacCpuClusters
{
    /// <summary>
    /// The cluster type of every logical CPU in cpuN order: 'E' (efficiency), 'P' (performance – the top tier, "Super" on M5 and later), 'M' (the
    /// middle tier of M5 Pro/Max and M6), '?' when unknown. From the "cluster-type" CFData of the IOPlatformDevice entries "cpu0", "cpu1" …
    /// host_processor_info returns the CPUs in the same order, so the loads can be named "E-Kern 1", "P-Kern 1". The order differs by chip (M1: E
    /// first; M6: E, S, P): never assumed. Empty on Intel and in a VM without these entries.
    /// </summary>
    public static char[] Read()
    {
        var types = new SortedDictionary<int, char>();
        IORegistry.ForEachService("IOPlatformDevice", entry =>
        {
            var name = IORegistry.Name(entry);
            if (!name.StartsWith("cpu", StringComparison.Ordinal) || !int.TryParse(name.AsSpan(3), out var index) || index is < 0 or > 1024)
            {
                return;
            }

            var type = IORegistry.PropertyText(entry, "cluster-type");
            types[index] = string.IsNullOrEmpty(type) ? '?' : char.ToUpperInvariant(type[0]);
        });

        return [.. types.Values];
    }
}
