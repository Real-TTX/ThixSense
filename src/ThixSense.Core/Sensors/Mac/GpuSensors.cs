using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The graphics processors ("gpu/0", "gpu/1" in the order of the IOAccelerators): load, renderer and tiler (Apple), memory, and on AMD cards of Intel
/// Macs temperature, fan, clocks and power – every tick from the "PerformanceStatistics" property.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class GpuSensors(MacPlatform platform) : IMacSensorGroup
{
    private const double Gibibyte = 1024.0 * 1024 * 1024;

    private int _count;

    public string Area => "gpu";

    public void Discover(MacCatalogBuilder catalog)
    {
        var samples = GpuStatisticsReader.ReadAll(withNames: true);
        _count = samples.Count;
        foreach (var gpu in samples)
        {
            var key = $"gpu/{gpu.Index}";
            catalog.AddHardware(key, gpu.DisplayName(platform.ChipName, platform.IsAppleSilicon), HardwareKind.Gpu);
            catalog.GpuKey ??= key;
            AddIf(catalog, gpu.LoadPercent, $"{key}/load", key, "GPU", SensorKind.Load);
            AddIf(catalog, gpu.RendererPercent, $"{key}/renderer", key, "Renderer", SensorKind.Load);
            AddIf(catalog, gpu.TilerPercent, $"{key}/tiler", key, "Tiler", SensorKind.Load);
            AddIf(catalog, gpu.MemoryLoadPercent, $"{key}/memory-load", key, T("Grafikspeicher", "Graphics memory"), SensorKind.Load);
            AddIf(catalog, gpu.MemoryUsedBytes, $"{key}/memory", key, T("Grafikspeicher belegt", "Graphics memory used"), SensorKind.Data);
            AddIf(catalog, gpu.Temperature, $"{key}/temperature", key, "GPU", SensorKind.Temperature);
            AddIf(catalog, gpu.FanPercent, $"{key}/fan", key, T("Lüfter", "Fan"), SensorKind.Control);
            AddIf(catalog, gpu.CoreClockMhz, $"{key}/clock", key, T("GPU-Takt", "GPU clock"), SensorKind.Clock);
            AddIf(catalog, gpu.MemoryClockMhz, $"{key}/memory-clock", key, T("Speichertakt", "Memory clock"), SensorKind.Clock);
            AddIf(catalog, gpu.PowerWatts, $"{key}/power", key, T("GPU-Leistung", "GPU power"), SensorKind.Power);
        }
    }

    public void Poll(MacTick tick)
    {
        var samples = GpuStatisticsReader.ReadAll(withNames: false);
        if (samples.Count != _count)
        {
            tick.HardwareChanged = true; // a GPU came or went (an eGPU)
        }

        foreach (var gpu in samples)
        {
            var key = $"gpu/{gpu.Index}";
            tick.Set($"{key}/load", gpu.LoadPercent);
            tick.Set($"{key}/renderer", gpu.RendererPercent);
            tick.Set($"{key}/tiler", gpu.TilerPercent);
            tick.Set($"{key}/memory-load", gpu.MemoryLoadPercent);
            tick.Set($"{key}/memory", gpu.MemoryUsedBytes / Gibibyte);
            tick.Set($"{key}/temperature", gpu.Temperature);
            tick.Set($"{key}/fan", gpu.FanPercent);
            tick.Set($"{key}/clock", gpu.CoreClockMhz);
            tick.Set($"{key}/memory-clock", gpu.MemoryClockMhz);
            tick.Set($"{key}/power", gpu.PowerWatts);
        }
    }

    public void Dispose()
    {
    }

    private static void AddIf(MacCatalogBuilder catalog, double? value, string key, string hardwareKey, string name, SensorKind kind)
    {
        if (value is not null)
        {
            catalog.AddSensor(key, hardwareKey, name, kind);
        }
    }
}
