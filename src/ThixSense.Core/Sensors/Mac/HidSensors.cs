using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The IOHID temperatures of Apple Silicon ("hid/PMU tdie1", "hid/pACC MTR Temp Sensor2" …), shown next to the SMC ones under their own keys.
/// When the SMC has no CPU or GPU core sensors (a chip without a table, macOS versions that hide them), the hottest HID cluster sensor
/// ("hid/cpu-max") and GPU sensor ("hid/gpu-max") stand in. The reader keeps its client; after a sleep it discovers again.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class HidSensors : IMacSensorGroup
{
    private HidTemperatureReader? _reader;
    private HashSet<string> _names = new(StringComparer.Ordinal);
    private List<string> _cpuSensors = [];
    private List<string> _gpuSensors = [];

    public string Area => "hid";

    /// <summary>Whether a temperature was found (Status: a Mac without SMC access may still have these).</summary>
    public bool HasSensors => _names.Count > 0;

    public void Discover(MacCatalogBuilder catalog)
    {
        _names = new HashSet<string>(StringComparer.Ordinal);
        _cpuSensors = [];
        _gpuSensors = [];
        if (!catalog.IsAppleSilicon)
        {
            return;
        }

        _reader ??= HidTemperatureReader.TryCreate();
        if (_reader is null)
        {
            return;
        }

        foreach (var name in _reader.Names.Order(Comparer<string>.Create(MacCatalogBuilder.NaturalCompare)))
        {
            _names.Add(name);
            catalog.AddSensor($"hid/{name}", HardwareOf(name, catalog), name, SensorKind.Temperature);
        }

        AddAggregates(catalog);
    }

    public void Poll(MacTick tick)
    {
        if (_reader is null)
        {
            return;
        }

        if (tick.AfterSleep)
        {
            _reader.Reset();
        }

        var values = _reader.Read();
        if (!_names.SetEquals(_reader.Names))
        {
            tick.HardwareChanged = true;
        }

        foreach (var (name, value) in values.Where(pair => _names.Contains(pair.Key)))
        {
            tick.Set($"hid/{name}", value);
        }

        SetMaximum(tick, "hid/cpu-max", _cpuSensors);
        SetMaximum(tick, "hid/gpu-max", _gpuSensors);
    }

    public void Dispose()
    {
        _reader?.Dispose();
        _reader = null;
    }

    private static string HardwareOf(string name, MacCatalogBuilder catalog) => HidSensorNames.GroupOf(name) switch
    {
        SmcGroup.Cpu => catalog.ClusterOrCpu(HidSensorNames.ClusterOf(name)),
        SmcGroup.Gpu => catalog.GpuKey ?? MacCatalogBuilder.FallbackGpuKey,
        SmcGroup.Storage => catalog.InternalDiskKey ?? MacCatalogBuilder.FallbackDiskKey,
        SmcGroup.Battery => MacCatalogBuilder.BatteryKey,
        _ => MacCatalogBuilder.BoardKey,
    };

    /// <summary>The stand-ins when the SMC has no core sensors: the CPU clusters (else the PMU die probes) and the GPU.</summary>
    private void AddAggregates(MacCatalogBuilder catalog)
    {
        if (!catalog.Contains("smc/cpu-max"))
        {
            _cpuSensors = [.. _names.Where(name => HidSensorNames.ClusterOf(name) is not null)];
            if (_cpuSensors.Count == 0)
            {
                _cpuSensors = [.. _names.Where(name => name.Contains("tdie", StringComparison.Ordinal))];
            }

            if (_cpuSensors.Count > 0)
            {
                catalog.AddSensor("hid/cpu-max", MacCatalogBuilder.CpuKey, T("CPU (heißester Sensor)", "CPU (hottest sensor)"), SensorKind.Temperature);
            }
        }

        if (!catalog.Contains("smc/gpu-max"))
        {
            _gpuSensors = [.. _names.Where(name => HidSensorNames.GroupOf(name) == SmcGroup.Gpu)];
            if (_gpuSensors.Count > 0)
            {
                catalog.AddSensor("hid/gpu-max", catalog.GpuKey ?? MacCatalogBuilder.FallbackGpuKey, T("GPU (heißester Sensor)", "GPU (hottest sensor)"), SensorKind.Temperature);
            }
        }
    }

    private static void SetMaximum(MacTick tick, string key, List<string> names)
    {
        var values = names.Select(name => tick.ValueOf($"hid/{name}")).OfType<double>().ToList();
        if (values.Count > 0)
        {
            tick.Set(key, values.Max());
        }
    }
}
