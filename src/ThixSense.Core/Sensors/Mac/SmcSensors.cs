using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// Temperatures, power, voltages, currents and fans from the SMC. The connection is opened once and kept; the keys are enumerated once (they do
/// not change while running); at discovery every key that describes a sensor is read once and kept when it is plausible; then those keys are read on
/// every tick. Apple Silicon has no package sensor: the hottest core ("smc/cpu-max") and the mean of the cores ("smc/cpu-average") are computed,
/// and the hottest GPU sensor ("smc/gpu-max"). When one tick of all keys takes longer than 20 ms, the keys without a name are read only every fifth
/// tick (their last value stands in between).
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class SmcSensors(MacPlatform platform) : IMacSensorGroup
{
    private const double SlowTickMilliseconds = 20;
    private const int SlowKeyEvery = 5;

    private readonly Dictionary<string, double> _lastValues = new(StringComparer.Ordinal);
    private AppleSmc? _smc;
    private List<SmcKeyDescription>? _kept;
    private Dictionary<string, double> _discoveryReadings = new(StringComparer.Ordinal);
    private List<SmcKeyDescription> _sensors = [];
    private List<string> _cpuCores = [];
    private List<string> _gpuSensors = [];
    private int _fanCount;
    private bool _readUnknownKeysSlowly;
    private long _tickCount;

    public string Area => "smc";

    /// <summary>Whether the SMC could be opened (Status: without it, no fans and on Intel no temperatures).</summary>
    public bool IsOpen => _smc is not null;

    public void Discover(MacCatalogBuilder catalog)
    {
        _sensors = [];
        _cpuCores = [];
        _gpuSensors = [];
        _fanCount = 0;
        _lastValues.Clear();
        _smc ??= AppleSmc.TryOpen();
        if (_smc is null)
        {
            return;
        }

        // the SMC's keys do not change while running: a new discovery (a disk plugged in) reuses the keys kept the first time
        _kept ??= ReadCandidates();
        _sensors = _kept;
        foreach (var description in _sensors)
        {
            var coreKind = catalog.IsAppleSilicon ? description.CoreKind : null;
            catalog.AddSensor($"smc/{description.Key}", catalog.HardwareOf(description.Group, description.Quantity, coreKind), description.Name,
                KindOf(description.Quantity));
        }

        AddAggregates(catalog);
        AddFans(catalog);
        catalog.SystemPowerKey ??= MacSensorRoles.SystemPowerKey(_discoveryReadings, catalog.HasBattery);
    }

    public void Poll(MacTick tick)
    {
        if (_smc is null)
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var skipUnknown = _readUnknownKeysSlowly && _tickCount % SlowKeyEvery != 0;
        foreach (var description in _sensors)
        {
            var key = $"smc/{description.Key}";
            if (skipUnknown && !description.IsKnown)
            {
                tick.Set(key, _lastValues.TryGetValue(key, out var last) ? last : null);
                continue;
            }

            if (_smc.ReadNumber(description.Key) is { } value && SmcKeyCatalog.IsPlausible(description.Quantity, value))
            {
                tick.Set(key, value);
                _lastValues[key] = value;
            }
        }

        PollFans(tick);
        PollAggregates(tick);
        WatchCost(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    public void Dispose()
    {
        _smc?.Dispose();
        _smc = null;
    }

    private static SensorKind KindOf(SmcQuantity quantity) => quantity switch
    {
        SmcQuantity.Power => SensorKind.Power,
        SmcQuantity.Voltage => SensorKind.Voltage,
        SmcQuantity.Current => SensorKind.Current,
        _ => SensorKind.Temperature,
    };

    /// <summary>
    /// Enumerates every key (one call each), reads every key that describes a sensor once and keeps the plausible ones in the order of their
    /// group and name; their readings go to <see cref="_discoveryReadings"/> (the choice of the system power).
    /// </summary>
    private List<SmcKeyDescription> ReadCandidates()
    {
        var started = Stopwatch.GetTimestamp();
        var keys = _smc!.AllKeys();
        var kept = new List<SmcKeyDescription>();
        _discoveryReadings = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (SmcKeyCatalog.Describe(key, platform.Family) is not { } description)
            {
                continue;
            }

            var value = _smc.ReadNumber(key);
            if (!SmcKeyCatalog.IsKeptAtDiscovery(description, value))
            {
                continue;
            }

            kept.Add(description);
            _discoveryReadings[key] = value!.Value;
        }

        var naturally = Comparer<string>.Create(MacCatalogBuilder.NaturalCompare);
        var ordered = kept.OrderBy(item => item.Group).ThenBy(item => item.CoreKind ?? ' ').ThenBy(item => item.Name, naturally).ToList();
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Log.Info($"macOS sensors: SMC with {keys.Count} keys, {ordered.Count} kept, enumerated and read in {milliseconds:0} ms");
        return ordered;
    }

    /// <summary>Apple Silicon: the computed CPU and GPU temperatures over the core sensors (unknown chips: the generic Tp/Te CPU keys).</summary>
    private void AddAggregates(MacCatalogBuilder catalog)
    {
        if (!catalog.IsAppleSilicon)
        {
            return;
        }

        _cpuCores = [.. _sensors.Where(item => item.Quantity == SmcQuantity.Temperature && item.CoreKind is 'P' or 'E').Select(item => item.Key)];
        if (_cpuCores.Count == 0)
        {
            _cpuCores = [.. _sensors.Where(IsGenericCpuProbe).Select(item => item.Key)];
        }

        _gpuSensors = [.. _sensors.Where(item => item.Quantity == SmcQuantity.Temperature && item.CoreKind == 'G').Select(item => item.Key)];
        if (_cpuCores.Count > 0)
        {
            catalog.AddSensor("smc/cpu-max", MacCatalogBuilder.CpuKey, T("CPU (heißester Kern)", "CPU (hottest core)"), SensorKind.Temperature);
            catalog.AddSensor("smc/cpu-average", MacCatalogBuilder.CpuKey, T("CPU (Durchschnitt der Kerne)", "CPU (average of the cores)"), SensorKind.Temperature);
        }

        if (_gpuSensors.Count > 0)
        {
            catalog.AddSensor("smc/gpu-max", catalog.GpuKey ?? MacCatalogBuilder.FallbackGpuKey, T("GPU (heißester Sensor)", "GPU (hottest sensor)"), SensorKind.Temperature);
        }
    }

    private static bool IsGenericCpuProbe(SmcKeyDescription description) =>
        !description.IsKnown && description.Quantity == SmcQuantity.Temperature && description.Group == SmcGroup.Cpu
        && (description.Key.StartsWith("Tp", StringComparison.Ordinal) || description.Key.StartsWith("Te", StringComparison.Ordinal));

    private void AddFans(MacCatalogBuilder catalog)
    {
        var count = _smc!.ReadNumber("FNum") ?? 0;
        _fanCount = count is > 0 and <= 10 ? (int)count : 0;
        for (var fan = 0; fan < _fanCount; fan++)
        {
            var keys = SmcKeyCatalog.FanKeys(fan);
            var name = _smc.Read(keys.Name)?.Text ?? FanName(fan, _fanCount);
            catalog.AddSensor($"smc/{keys.Actual}", MacCatalogBuilder.FansKey, name, SensorKind.Fan);
            catalog.AddSensor($"smc/{keys.Target}", MacCatalogBuilder.FansKey, F("{0} (Soll)", "{0} (target)", name), SensorKind.Fan);
        }
    }

    /// <summary>Without a name from the SMC: "Lüfter" for one fan, "Lüfter links" / "Lüfter rechts" for two, else "Lüfter n".</summary>
    private static string FanName(int fan, int count) => count switch
    {
        1 => T("Lüfter", "Fan"),
        2 => fan == 0 ? T("Lüfter links", "Left fan") : T("Lüfter rechts", "Right fan"),
        _ => F("Lüfter {0}", "Fan {0}", fan + 1),
    };

    /// <summary>The fans: an Apple Silicon fan at rest reads 0 RPM – a real value.</summary>
    private void PollFans(MacTick tick)
    {
        for (var fan = 0; fan < _fanCount; fan++)
        {
            var keys = SmcKeyCatalog.FanKeys(fan);
            tick.Set($"smc/{keys.Actual}", _smc!.ReadNumber(keys.Actual) is { } actual and >= 0 and < 100_000 ? actual : null);
            tick.Set($"smc/{keys.Target}", _smc.ReadNumber(keys.Target) is { } target and >= 0 and < 100_000 ? target : null);
        }
    }

    private void PollAggregates(MacTick tick)
    {
        var cores = Values(tick, _cpuCores);
        if (cores.Count > 0)
        {
            tick.Set("smc/cpu-max", cores.Max());
            tick.Set("smc/cpu-average", cores.Average());
        }

        var gpu = Values(tick, _gpuSensors);
        if (gpu.Count > 0)
        {
            tick.Set("smc/gpu-max", gpu.Max());
        }
    }

    /// <summary>The temperatures of these keys this tick that are real readings (above 10 °C: broken probes report less).</summary>
    private static List<double> Values(MacTick tick, List<string> keys) =>
        [.. keys.Select(key => tick.ValueOf($"smc/{key}")).OfType<double>().Where(value => value is > 10 and < 125)];

    private void WatchCost(double milliseconds)
    {
        if (_tickCount++ == 1)
        {
            Log.Info($"macOS sensors: one SMC tick ({_sensors.Count} keys, {_fanCount} fans) took {milliseconds:0.0} ms");
        }

        if (_readUnknownKeysSlowly || milliseconds <= SlowTickMilliseconds || _sensors.TrueForAll(item => item.IsKnown))
        {
            return;
        }

        _readUnknownKeysSlowly = true;
        Log.Info($"macOS sensors: one SMC tick took {milliseconds:0} ms – the keys without a name are read every {SlowKeyEvery}th tick from now on");
    }
}
