using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// CPU load (total, per cluster, per logical CPU) and memory as Activity Monitor shows it, every tick from the Mach counters (deltas of the ticks).
/// Works everywhere, also in a VM and under Rosetta.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MachSensors : IMacSensorGroup
{
    private const double Gibibyte = 1024.0 * 1024 * 1024;

    /// <summary>The clusters from the fastest to the slowest (the order of their hardware).</summary>
    private static readonly char[] ClusterOrder = ['P', 'M', 'E'];

    /// <summary>The CPU ticks of the last full window (kept over a new discovery: <see cref="CounterWindow{T}"/>).</summary>
    private readonly CounterWindow<CoreTicks[]> _window = new();

    private char[] _clusterTypes = [];
    private int _coreCount;

    public string Area => "mach";

    public void Discover(MacCatalogBuilder catalog)
    {
        _clusterTypes = catalog.IsAppleSilicon ? ReadClusterTypes() : [];
        _coreCount = MachCounters.ReadCoreTicks()?.Length ?? 0;
        foreach (var tier in ClusterOrder.Where(_clusterTypes.Contains))
        {
            catalog.AddCluster(tier);
        }

        catalog.AddSensor("mach/cpu/load/total", MacCatalogBuilder.CpuKey, T("CPU gesamt", "CPU total"), SensorKind.Load);
        foreach (var tier in ClusterOrder.Where(_clusterTypes.Contains))
        {
            catalog.AddSensor($"mach/cpu/load/{tier}", catalog.ClusterOrCpu(tier), F("{0}-Kerne", "{0}-cores", tier), SensorKind.Load);
        }

        var physical = Sysctl.GetInteger("hw.physicalcpu") ?? 0;
        var logical = Sysctl.GetInteger("hw.logicalcpu") ?? 0;
        var threadNames = _clusterTypes.Length == 0 && logical > physical && physical > 0;
        var counters = new Dictionary<char, int>();
        for (var core = 0; core < _coreCount; core++)
        {
            var type = core < _clusterTypes.Length ? _clusterTypes[core] : '?';
            counters[type] = counters.TryGetValue(type, out var count) ? count + 1 : 1;
            var name = type is 'E' or 'P' or 'M' ? F("{0}-Kern {1}", "{0}-core {1}", type, counters[type]) : threadNames ? $"Thread {core + 1}" : F("Kern {0}", "Core {0}", core + 1);
            catalog.AddSensor($"mach/cpu/load/{core}", catalog.ClusterOrCpu(type), name, SensorKind.Load);
        }

        catalog.AddSensor("mach/memory/load", MacCatalogBuilder.MemoryKey, T("Auslastung", "Load"), SensorKind.Load);
        catalog.AddSensor("mach/memory/pressure", MacCatalogBuilder.MemoryKey, T("Speicherdruck", "Memory pressure"), SensorKind.Load);
        catalog.AddSensor("mach/memory/used", MacCatalogBuilder.MemoryKey, T("Belegt", "Used"), SensorKind.Data);
        catalog.AddSensor("mach/memory/available", MacCatalogBuilder.MemoryKey, T("Verfügbar", "Available"), SensorKind.Data);
        catalog.AddSensor("mach/memory/app", MacCatalogBuilder.MemoryKey, T("App-Speicher", "App memory"), SensorKind.Data);
        catalog.AddSensor("mach/memory/wired", MacCatalogBuilder.MemoryKey, T("Reserviert", "Wired"), SensorKind.Data);
        catalog.AddSensor("mach/memory/compressed", MacCatalogBuilder.MemoryKey, T("Komprimiert", "Compressed"), SensorKind.Data);
        catalog.AddSensor("mach/memory/cached", MacCatalogBuilder.MemoryKey, T("Zwischengespeicherte Dateien", "Cached files"), SensorKind.Data);
        catalog.AddSensor("mach/memory/swap", MacCatalogBuilder.MemoryKey, T("Ausgelagert", "Swap used"), SensorKind.Data);
    }

    public void Poll(MacTick tick)
    {
        PollLoad(tick);
        if (MachCounters.ReadMemory() is not { } memory)
        {
            return;
        }

        tick.Set("mach/memory/load", memory.Used * 100.0 / memory.Total);
        tick.Set("mach/memory/used", memory.Used / Gibibyte);
        tick.Set("mach/memory/available", memory.Available / Gibibyte);
        tick.Set("mach/memory/app", memory.AppMemory / Gibibyte);
        tick.Set("mach/memory/wired", memory.Wired / Gibibyte);
        tick.Set("mach/memory/compressed", memory.Compressed / Gibibyte);
        tick.Set("mach/memory/cached", memory.CachedFiles / Gibibyte);
        tick.Set("mach/memory/swap", memory.SwapUsed / Gibibyte);
        tick.Set("mach/memory/pressure", memory.PressurePercent);
    }

    public void Dispose()
    {
    }

    private void PollLoad(MacTick tick)
    {
        var ticks = MachCounters.ReadCoreTicks();
        var timestamp = Stopwatch.GetTimestamp();
        if (ticks is null)
        {
            return;
        }

        if (_coreCount > 0 && ticks.Length != _coreCount)
        {
            tick.HardwareChanged = true; // a CPU went on- or offline
        }

        if (_window.Advance(ticks, timestamp, tick.AfterSleep) is not { } window)
        {
            _window.RepeatLast(tick); // too soon after the last poll (a new discovery in this tick): the loads of the last full window
            return;
        }

        var (perCore, total) = MacSensorMath.CpuLoad(window.Previous, ticks);
        _window.Set(tick, "mach/cpu/load/total", total);
        for (var core = 0; core < perCore.Length; core++)
        {
            _window.Set(tick, $"mach/cpu/load/{core}", perCore[core]);
        }

        foreach (var tier in ClusterOrder.Where(_clusterTypes.Contains))
        {
            var loads = perCore.Where((load, core) => core < _clusterTypes.Length && _clusterTypes[core] == tier && double.IsFinite(load)).ToList();
            _window.Set(tick, $"mach/cpu/load/{tier}", loads.Count > 0 ? loads.Average() : null);
        }
    }

    /// <summary>The cluster types, or none when the IORegistry cannot tell (then the loads are "Kern n").</summary>
    private static char[] ReadClusterTypes()
    {
        try
        {
            var types = MacCpuClusters.Read();
            return types.All(type => type is 'E' or 'P' or 'M') ? types : [];
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"macOS sensors: the CPU clusters could not be read ({exception.GetType().Name}: {exception.Message})");
            return [];
        }
    }
}
