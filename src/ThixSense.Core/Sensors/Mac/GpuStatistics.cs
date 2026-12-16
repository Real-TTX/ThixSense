using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>One GPU's PerformanceStatistics in base units (null = this driver does not publish it).</summary>
internal sealed record GpuSample(int Index, string? Model, int? CoreCount, double? LoadPercent, double? RendererPercent, double? TilerPercent,
    double? MemoryUsedBytes, double? MemoryLoadPercent, double? Temperature, double? FanPercent, double? CoreClockMhz, double? MemoryClockMhz,
    double? PowerWatts)
{
    /// <summary>A Mac's model identifier ("Mac15,6", "MacBookPro16,1", "iMac19,1") – not the name of a GPU.</summary>
    public static bool IsModelIdentifier(string text) =>
        text.Contains(',', StringComparison.Ordinal) && !text.Contains(' ', StringComparison.Ordinal) && char.IsAsciiDigit(text[^1]);

    /// <summary>The name of its hardware: "Apple M3 Pro GPU (18 Kerne)", "AMD Radeon Pro 5500 XT", "Grafik".</summary>
    public string DisplayName(string chipName, bool isAppleSilicon)
    {
        var graphics = T("Grafik", "Graphics");
        var name = Model ?? (isAppleSilicon && chipName.Length > 0 ? chipName : graphics);
        if (isAppleSilicon && name != graphics && !name.Contains("GPU", StringComparison.Ordinal))
        {
            name += " GPU";
        }

        return CoreCount is { } cores ? F("{0} ({1} Kerne)", "{0} ({1} cores)", name, cores) : name;
    }

    /// <summary>
    /// The values of a PerformanceStatistics dictionary (pure). Apple Silicon (AGXAccelerator): "Device Utilization %", "Renderer Utilization %",
    /// "Tiler Utilization %", "In use system memory" (bytes). AMD (Intel Macs): "GPU Activity(%)" (their "Device Utilization %" stays 0),
    /// "Temperature(C)" (0 = no sensor), "Fan Speed(%)", "Core Clock(MHz)", "Memory Clock(MHz)", "Total Power(W)", "inUseVidMemoryBytes" /
    /// "vramUsedBytes" and "vramFreeBytes". Intel graphics: "Device Utilization %".
    /// </summary>
    public static GpuSample From(int index, string? model, int? coreCount, IReadOnlyDictionary<string, double> statistics)
    {
        double? Number(string key) => statistics.TryGetValue(key, out var value) && double.IsFinite(value) ? value : null;
        double? Percent(string key) => Number(key) is { } value and >= 0 ? Math.Min(100, value) : null;

        var amdActivity = Percent("GPU Activity(%)");
        var utilization = Percent("Device Utilization %");
        var used = Number("In use system memory") ?? Number("inUseVidMemoryBytes") ?? Number("vramUsedBytes");
        var free = Number("vramFreeBytes");
        double? memoryLoad = used is >= 0 && free is >= 0 && used + free > 0 ? used * 100 / (used + free) : null;
        var temperature = Number("Temperature(C)");
        var power = Number("Total Power(W)");
        return new GpuSample(
            index,
            model,
            coreCount,
            amdActivity is > 0 ? amdActivity : utilization ?? amdActivity,
            Percent("Renderer Utilization %"),
            Percent("Tiler Utilization %"),
            used is >= 0 ? used : null,
            memoryLoad,
            temperature is > 0 and <= 150 ? temperature : null,
            Percent("Fan Speed(%)"),
            Number("Core Clock(MHz)") is > 0 and < 10_000 and var core ? core : null,
            Number("Memory Clock(MHz)") is > 0 and < 50_000 and var memory ? memory : null,
            power is >= 0 and <= 1000 ? power : null);
    }
}

/// <summary>
/// GPU load and memory from the "PerformanceStatistics" of every IOAccelerator (no rights; what Activity Monitor, exelban/stats and nvtop read).
/// Only that one property is copied (copying every accelerator property takes milliseconds). A VM's paravirtual GPU may publish a few keys or
/// none. The clock and power of an Apple Silicon GPU come from IOReport (<see cref="SocMetricsReader"/>).
/// </summary>
[SupportedOSPlatform("macos")]
internal static class GpuStatisticsReader
{
    /// <summary>Every accelerator with statistics; <paramref name="withNames"/> also reads its model and core count (discovery only).</summary>
    public static List<GpuSample> ReadAll(bool withNames)
    {
        var result = new List<GpuSample>();
        IORegistry.ForEachService("IOAccelerator", entry =>
        {
            var statistics = IORegistry.CopyProperty(entry, "PerformanceStatistics");
            try
            {
                if (!CoreFoundation.IsDictionary(statistics))
                {
                    return;
                }

                var model = withNames ? Model(entry) : null;
                var cores = withNames ? IORegistry.PropertyLong(entry, "gpu-core-count") : null;
                result.Add(GpuSample.From(result.Count, model, cores is > 0 and < 10_000 ? (int)cores.Value : null, CoreFoundation.NumbersOf(statistics)));
            }
            finally
            {
                CoreFoundation.Release(statistics);
            }
        });

        return result;
    }

    /// <summary>
    /// "model" of the accelerator or its PCI provider (a CFData "AMD Radeon Pro 5500M\0" or a CFString), or null. The search through the providers
    /// may reach the platform expert, whose "model" is the Mac's identifier ("Mac15,6"): that is no GPU name.
    /// </summary>
    private static string? Model(uint entry)
    {
        var value = IORegistry.SearchProperty(entry, "model", parents: true);
        try
        {
            var text = CoreFoundation.ToTextOrDataText(value)?.Trim();
            return string.IsNullOrEmpty(text) || GpuSample.IsModelIdentifier(text) ? null : text;
        }
        finally
        {
            CoreFoundation.Release(value);
        }
    }
}
