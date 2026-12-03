using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The power of CPU, GPU, Neural Engine and DRAM and the clocks of the CPU clusters and the GPU on Apple Silicon, every tick from one IOReport delta
/// (energy ÷ real elapsed time; clocks from the residencies and the DVFS tables of "pmgr"). Not in a VM (no channels there). On macOS 27 the CPU,
/// ANE and DRAM counters may freeze: such a value is left out (<see cref="MacSensorMath.FilterPower"/>), and after a few ticks the status says so.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class IOReportSensors(MacPlatform platform) : IMacSensorGroup
{
    /// <summary>After this many ticks in a row without a CPU power under load the counter counts as frozen (status hint).</summary>
    private const int FrozenTicks = 5;

    private static readonly (string Group, string? SubGroup)[] Groups =
    [
        ("Energy Model", null), ("CPU Stats", "CPU Core Performance States"), ("GPU Stats", "GPU Performance States"),
    ];

    private IOReportSampler? _sampler;
    private SocFrequencyTables? _tables;
    private bool _tablesRead;
    private string? _systemPowerKey;
    private int _cpuPowerMissing;

    public string Area => "ioreport";

    /// <summary>macOS 27 keeps the CPU power back (the counter did not move under load for several ticks).</summary>
    public bool IsCpuPowerFrozen => _cpuPowerMissing >= FrozenTicks;

    public void Discover(MacCatalogBuilder catalog)
    {
        _systemPowerKey = catalog.SystemPowerKey;
        _cpuPowerMissing = 0;
        if (!catalog.IsAppleSilicon || platform.IsVirtualMachine)
        {
            return;
        }

        if (!_tablesRead)
        {
            _tablesRead = true;
            _tables = SocFrequencyTables.Read();
        }

        _sampler ??= IOReportSampler.TryCreate(Groups);
        if (_sampler is null)
        {
            return;
        }

        var channels = _sampler.SubscribedChannels();
        AddPower(catalog, channels);
        AddClocks(catalog, channels);
        _sampler.Sample(); // the baseline of the first delta
    }

    public void Poll(MacTick tick)
    {
        if (_sampler?.Sample() is not { } interval)
        {
            return;
        }

        var metrics = SocMetricsReader.Interpret(interval, _tables);
        var systemPower = tick.ValueOf(_systemPowerKey);
        var cpuLoad = tick.ValueOf("mach/cpu/load/total") ?? 0;
        double? Filter(double? watts, bool mayFreeze) => MacSensorMath.FilterPower(watts, mayFreeze, systemPower, cpuLoad, platform.OsMajorVersion);

        var cpuPower = Filter(metrics.CpuPower, mayFreeze: true);
        _cpuPowerMissing = metrics.CpuPower is not null && cpuPower is null ? _cpuPowerMissing + 1 : 0;
        tick.Set("ioreport/cpu-power", cpuPower);
        tick.Set("ioreport/gpu-power", Filter(metrics.GpuPower, mayFreeze: false));
        tick.Set("ioreport/ane-power", Filter(metrics.AnePower, mayFreeze: true));
        tick.Set("ioreport/dram-power", Filter(metrics.DramPower, mayFreeze: true));
        foreach (var (tier, clock) in metrics.ClusterClockMhz)
        {
            tick.Set($"ioreport/clock/{tier}", clock);
        }

        tick.Set("ioreport/gpu-clock", metrics.GpuClockMhz);
    }

    public void Dispose()
    {
        _sampler?.Dispose();
        _sampler = null;
    }

    private static void AddPower(MacCatalogBuilder catalog, List<IOReportChannel> channels)
    {
        var energy = channels.Where(channel => channel.Group == "Energy Model").Select(channel => channel.Name).ToList();
        if (energy.Exists(name => name.EndsWith("CPU Energy", StringComparison.Ordinal)))
        {
            catalog.AddSensor("ioreport/cpu-power", MacCatalogBuilder.CpuKey, "CPU-Leistung", SensorKind.Power);
        }

        if (energy.Contains("GPU Energy"))
        {
            catalog.AddSensor("ioreport/gpu-power", catalog.GpuKey ?? MacCatalogBuilder.FallbackGpuKey, "GPU-Leistung", SensorKind.Power);
        }

        if (energy.Exists(name => name.StartsWith("ANE", StringComparison.Ordinal)))
        {
            catalog.AddSensor("ioreport/ane-power", MacCatalogBuilder.CpuKey, "Neural Engine", SensorKind.Power);
        }

        if (energy.Exists(name => name.StartsWith("DRAM", StringComparison.Ordinal)))
        {
            catalog.AddSensor("ioreport/dram-power", MacCatalogBuilder.MemoryKey, "DRAM-Leistung", SensorKind.Power);
        }
    }

    private void AddClocks(MacCatalogBuilder catalog, List<IOReportChannel> channels)
    {
        if (_tables is null)
        {
            return;
        }

        var tiers = channels.Where(channel => channel.Group == "CPU Stats").Select(channel => SocMetricsReader.TierOf(channel.Name)).OfType<char>().ToHashSet();
        foreach (var tier in new[] { 'P', 'M', 'E' }.Where(tiers.Contains))
        {
            var table = tier == 'P' || (tier == 'M' && tiers.Contains('E')) ? _tables.PerformanceMhz : _tables.EfficiencyMhz;
            if (table.Length > 0)
            {
                catalog.AddSensor($"ioreport/clock/{tier}", catalog.ClusterOrCpu(tier), $"{tier}-Cluster", SensorKind.Clock);
            }
        }

        if (_tables.GpuMhz.Length > 1 && channels.Exists(channel => channel.Group == "GPU Stats" && channel.Name == "GPUPH"))
        {
            catalog.AddSensor("ioreport/gpu-clock", catalog.GpuKey ?? MacCatalogBuilder.FallbackGpuKey, "GPU-Takt", SensorKind.Clock);
        }
    }
}
