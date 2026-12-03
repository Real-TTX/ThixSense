using System.Runtime.Versioning;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// Without rights LibreHardwareMonitor's CPU power and clocks are 0 or empty; Windows' own counters have them (research §3.1): the Energy Meter
/// (RAPL, mW – package and per core) and the actual frequency of every logical processor. Their values go into LHM's OWN keys ("Package",
/// "Core #3 (SMU)", "Core #3", "Cores (Average)"), so favourites and alerts stay the same when the sensor service comes and reads them with rights.
/// A computer without these counters (Windows 10 has no "Actual Frequency", not every processor reports RAPL) simply gets fewer sensors.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CpuCounterReader : IDisposable
{
    private const string EnergyMeter = @"\Energy Meter(*)\Power";
    private const string ActualFrequency = @"\Processor Information(*)\Actual Frequency";
    private const string Performance = @"\Processor Information(*)\% Processor Performance";
    private const string NominalFrequency = @"\Processor Information(*)\Processor Frequency";

    private readonly CpuTopologyInfo? _topology = CpuTopology.Read();
    private readonly Dictionary<string, string> _powerSources = [];
    private readonly Dictionary<string, string> _clockSources = [];
    private readonly List<string> _averageClocks = [];
    private PdhQuery? _query = PdhQuery.Open([EnergyMeter, ActualFrequency, Performance, NominalFrequency]);

    /// <summary>The keys this reader fills (they stay in the catalog of a CPU without rights).</summary>
    public IReadOnlySet<string> FilledKeys => _powerSources.Keys.Concat(_clockSources.Keys).Concat(_averageClocks).ToHashSet();

    /// <summary>
    /// Maps the CPU's sensors onto the counters that exist here (called at every discovery; the query opened with the reader, so rates and
    /// averages have their second sample by then).
    /// </summary>
    public void Map(IReadOnlyList<RawSensor> cpuSensors)
    {
        _powerSources.Clear();
        _clockSources.Clear();
        _averageClocks.Clear();
        if (_query is null)
        {
            return;
        }

        _query.Collect();
        var energyInstances = _query.Instances(EnergyMeter);
        foreach (var (key, instance) in MapPower(cpuSensors, energyInstances))
        {
            _powerSources[key] = instance;
        }

        var clocks = _query.Has(ActualFrequency) || (_query.Has(Performance) && _query.Has(NominalFrequency));
        if (!clocks || _topology is null)
        {
            return;
        }

        foreach (var (key, instance) in MapClocks(cpuSensors, _topology.Cores))
        {
            _clockSources[key] = instance;
        }

        _averageClocks.AddRange(cpuSensors.Where(sensor => sensor.Type == "Clock" && sensor.Name == SensorMapping.AverageClockName).Select(sensor => sensor.Key));
    }

    /// <summary>Collects the counters and writes the mapped values (W, MHz).</summary>
    public void Fill(IDictionary<string, double> values)
    {
        if (_query is null || (_powerSources.Count == 0 && _clockSources.Count == 0 && _averageClocks.Count == 0))
        {
            return;
        }

        _query.Collect();
        var energy = _query.Read(EnergyMeter).ToDictionary(item => item.Instance, item => item.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, instance) in _powerSources)
        {
            if (energy.TryGetValue(instance, out var milliwatts))
            {
                values[key] = milliwatts / 1000;
            }
        }

        var frequencies = Frequencies();
        var coreClocks = new List<double>();
        foreach (var (key, instance) in _clockSources)
        {
            if (frequencies.TryGetValue(instance, out var megahertz) && megahertz > 0)
            {
                values[key] = megahertz;
                coreClocks.Add(megahertz);
            }
        }

        var average = coreClocks.Count > 0 ? coreClocks.Average() : frequencies.GetValueOrDefault("_Total");
        foreach (var key in _averageClocks)
        {
            if (average > 0)
            {
                values[key] = average;
            }
        }
    }

    /// <summary>
    /// The power sensors fed by the Energy Meter: AMD "Package" ← "…_PKG", "Core #k (SMU)" ← "…_Core{k-1}_CORE"; Intel "CPU Package" ← "…_PKG",
    /// "CPU Cores" ← "…_PP0", "CPU Graphics" ← "…_PP1", "CPU Memory" ← "…_DRAM". Pure: tested with the instance names of real machines.
    /// </summary>
    public static IReadOnlyDictionary<string, string> MapPower(IReadOnlyList<RawSensor> cpuSensors, IReadOnlyList<string> energyInstances)
    {
        var map = new Dictionary<string, string>();
        string? Instance(string suffix) =>
            energyInstances.FirstOrDefault(instance => instance.StartsWith("RAPL_Package0", StringComparison.OrdinalIgnoreCase)
                                                       && instance.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        foreach (var sensor in cpuSensors.Where(sensor => sensor.Type == "Power"))
        {
            var instance = sensor.Name switch
            {
                "Package" or "CPU Package" => Instance("_PKG"),
                "CPU Cores" => Instance("_PP0"),
                "CPU Graphics" => Instance("_PP1"),
                "CPU Memory" => Instance("_DRAM"),
                _ when sensor.Name.EndsWith(" (SMU)", StringComparison.Ordinal) && SensorMapping.CoreNumberOf(sensor.Name[..^6]) is { } core
                    => Instance($"_Core{core - 1}_CORE"),
                _ => null,
            };
            if (instance is not null)
            {
                map[sensor.Key] = instance;
            }
        }

        return map;
    }

    /// <summary>
    /// The clock of every core ← the counter instance of its first logical processor ("0,4"): the core clocks of LHM in their order (by index)
    /// paired with Windows' cores in theirs. Different counts (an unusual topology): no per-core clocks.
    /// </summary>
    public static IReadOnlyDictionary<string, string> MapClocks(IReadOnlyList<RawSensor> cpuSensors, IReadOnlyList<CpuCore> cores)
    {
        var coreClocks = cpuSensors.Where(SensorMapping.IsCoreClock).OrderBy(sensor => sensor.Index).ToList();
        if (coreClocks.Count == 0 || coreClocks.Count != cores.Count)
        {
            return new Dictionary<string, string>();
        }

        return coreClocks.Zip(cores).ToDictionary(pair => pair.First.Key, pair => pair.Second.CounterInstance);
    }

    /// <summary>The frequency of every processor instance: "Actual Frequency" (Windows 11), else performance × nominal frequency.</summary>
    private Dictionary<string, double> Frequencies()
    {
        var actual = _query!.Read(ActualFrequency);
        if (actual.Count > 0)
        {
            return actual.ToDictionary(item => item.Instance, item => item.Value, StringComparer.OrdinalIgnoreCase);
        }

        var nominal = _query.Read(NominalFrequency).ToDictionary(item => item.Instance, item => item.Value, StringComparer.OrdinalIgnoreCase);
        return _query.Read(Performance)
            .Where(item => nominal.ContainsKey(item.Instance))
            .ToDictionary(item => item.Instance, item => item.Value * nominal[item.Instance] / 100, StringComparer.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _query?.Dispose();
        _query = null;
    }
}
