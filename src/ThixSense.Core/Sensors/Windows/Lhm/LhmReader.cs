using System.Diagnostics;
using System.Runtime.Versioning;
using LibreHardwareMonitor.Hardware;
using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.Sensors.Windows.Lhm;

/// <summary>Which groups of LibreHardwareMonitor a reader opens.</summary>
internal sealed record LhmGroups(bool Cpu, bool Gpu, bool Memory, bool Motherboard, bool Storage, bool Network, bool Battery, bool Controller,
    bool Psu, bool PowerMonitor)
{
    /// <summary>
    /// In the app's process: everything that needs no rights. The mainboard (SuperIO/EC need PawnIO) and the drives (DiskInfoToolkit finds none
    /// without rights and starts two threads) only when this process happens to have the rights.
    /// </summary>
    public static LhmGroups InProcess(bool elevated, bool pawnIo) =>
        new(Cpu: true, Gpu: true, Memory: true, Motherboard: elevated && pawnIo, Storage: elevated, Network: true, Battery: true, Controller: true,
            Psu: true, PowerMonitor: true);

    /// <summary>In the sensor service (LocalSystem, PawnIO): what needs rights – CPU, mainboard (SuperIO, EC), drives (SMART), memory modules.</summary>
    public static LhmGroups Service { get; } =
        new(Cpu: true, Gpu: false, Memory: true, Motherboard: true, Storage: true, Network: false, Battery: false, Controller: false, Psu: false,
            PowerMonitor: false);
}

/// <summary>
/// One LibreHardwareMonitor <see cref="Computer"/> (research §1.5, §8). LHM is not thread-safe: one owner thread does Open, every Update, the
/// reading and Close (the hub's thread in the app, the poll thread in the service); its HardwareAdded/Removed come from foreign threads and only
/// set a flag. ValuesTimeWindow is zero on every sensor (LHM would keep a day of values per sensor). Each hardware is updated on its own in
/// try/catch at its cadence – drives and battery every 5 s, mainboard and memory every 2 s, the rest every poll – so a broken device never stops
/// the others (its failures are logged throttled: <see cref="RepeatedFailures"/>). A hard disk is updated only when <see cref="HardDiskGuard"/>
/// allows it (SMART wakes a disk in standby). Sensors that give nothing are left out: without rights LHM's CPU temperatures, clocks, power and
/// voltages are 0, empty or the fake 1.55 V (<see cref="SensorMapping.ShowSensor"/>). The battery's power and current come signed (LHM renames
/// them "Charge …" / "Discharge …" at every update and gives the amount): positive while charging, negative while discharging.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class LhmReader : IDisposable
{
    private static readonly TimeSpan HardwareCheckInterval = TimeSpan.FromSeconds(60);

    private readonly Computer _computer;
    private readonly Dictionary<string, long> _nextUpdate = [];
    private readonly HashSet<string> _hadValue = [];
    private readonly Dictionary<string, (ISensor Sensor, RawSensor Raw)> _shown = [];
    private readonly Dictionary<string, (ISensor Sensor, RawSensor Raw)> _withoutValue = [];
    private readonly HashSet<string> _signedKeys = [];
    private readonly RepeatedFailures _failures = new();
    private readonly HardDiskGuard _hardDisks = new();
    private List<IHardware> _walked = [];
    private volatile bool _hardwareChanged;
    private long _nextHardwareCheck;
    private long _version;
    private bool _isOpen;

    public LhmReader(LhmGroups groups)
    {
        _computer = new Computer
        {
            IsCpuEnabled = groups.Cpu,
            IsGpuEnabled = groups.Gpu,
            IsMemoryEnabled = groups.Memory,
            IsMotherboardEnabled = groups.Motherboard,
            IsStorageEnabled = groups.Storage,
            IsNetworkEnabled = groups.Network,
            IsBatteryEnabled = groups.Battery,
            IsControllerEnabled = groups.Controller,
            IsPsuEnabled = groups.Psu,
            IsPowerMonitorEnabled = groups.PowerMonitor,
        };
        _computer.HardwareAdded += _ => _hardwareChanged = true;
        _computer.HardwareRemoved += _ => _hardwareChanged = true;
    }

    /// <summary>Opens LibreHardwareMonitor (0.6–1.5 s: the GPU libraries are the biggest part).</summary>
    public void Open()
    {
        if (_isOpen)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        _computer.Open();
        _isOpen = true;
        Log.Info($"LibreHardwareMonitor opened in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Walks the hardware anew and updates every piece once (so the catalog knows which sensors give values).</summary>
    public void Refresh()
    {
        _hardwareChanged = false;
        _walked = Walk();
        _nextUpdate.Clear();
        foreach (var hardware in _walked)
        {
            UpdateSafely(hardware);
        }

        _nextHardwareCheck = Environment.TickCount64 + (long)HardwareCheckInterval.TotalMilliseconds;
    }

    /// <summary>Every sensor of one kind of hardware ("Cpu") in LHM's words – also those that will not be shown (the CPU fill-in maps onto them).</summary>
    public IReadOnlyList<RawSensor> SensorsOf(string hardwareType) =>
        _walked.Where(hardware => hardware.HardwareType.ToString() == hardwareType).SelectMany(hardware => hardware.Sensors).Select(ToRaw).ToList();

    /// <summary>
    /// The catalog of what gives values. <paramref name="limited"/>: no rights (the CPU keeps only its loads); <paramref name="filledKeys"/>:
    /// sensors another reader fills (kept, their LHM value is ignored); <paramref name="include"/>: hardware to show (network: real adapters);
    /// <paramref name="nameOf"/>: a better name (the adapter's description instead of "Ethernet 2"). Hardware without a shown sensor is left out
    /// unless it is the parent of shown hardware.
    /// </summary>
    public RawCatalog Catalog(bool limited, IReadOnlySet<string> filledKeys, Func<IHardware, bool>? include = null, Func<IHardware, string?>? nameOf = null)
    {
        _shown.Clear();
        _withoutValue.Clear();
        _signedKeys.Clear();
        var hardware = new List<RawHardware>();
        var sensors = new List<RawSensor>();
        foreach (var item in _walked)
        {
            if (include is not null && !include(item))
            {
                continue;
            }

            var type = item.HardwareType.ToString();
            var shownHere = 0;
            foreach (var sensor in item.Sensors)
            {
                var raw = ToRaw(sensor);
                if (item.HardwareType == HardwareType.Battery && raw.Type is "Power" or "Current")
                {
                    _signedKeys.Add(raw.Key);
                }

                var hasValue = HasValue(sensor, raw);
                if (hasValue)
                {
                    _hadValue.Add(raw.Key);
                }

                var filled = filledKeys.Contains(raw.Key);
                if (!SensorMapping.ShowSensor(type, raw, hasValue || _hadValue.Contains(raw.Key), limited, filled))
                {
                    if (!(limited && type == "Cpu"))
                    {
                        _withoutValue[raw.Key] = (sensor, raw);
                    }

                    continue;
                }

                sensors.Add(raw);
                shownHere++;
                if (!filled)
                {
                    _shown[raw.Key] = (sensor, raw);
                }
            }

            if (shownHere > 0 || _walked.Any(child => child.Parent == item && child.Sensors.Length > 0))
            {
                hardware.Add(new RawHardware(item.Identifier.ToString(), nameOf?.Invoke(item) ?? item.Name, type, item.Parent?.Identifier.ToString()));
            }
        }

        var keys = hardware.Select(item => item.Key).ToHashSet();
        return new RawCatalog(hardware, sensors.Where(sensor => keys.Contains(sensor.HardwareKey)).ToList(), ++_version);
    }

    /// <summary>
    /// Updates what is due and writes the values of the shown sensors. False when the hardware changed: LHM said so, a hidden sensor began to give
    /// values, or the list of hardware differs (LHM adds memory modules found later without saying so – checked every 60 s).
    /// </summary>
    public bool Update(IDictionary<string, double> values)
    {
        var now = Environment.TickCount64;
        foreach (var hardware in _walked)
        {
            var key = hardware.Identifier.ToString();
            if (!_nextUpdate.TryGetValue(key, out var due) || now >= due)
            {
                UpdateSafely(hardware);
                _nextUpdate[key] = now + IntervalOf(hardware.HardwareType);
            }
        }

        foreach (var (key, (sensor, raw)) in _shown)
        {
            if (sensor.Value is { } value && SensorMapping.IsValue(raw, value))
            {
                values[key] = _signedKeys.Contains(key) ? SensorMapping.SignedBatteryValue(sensor.Name, value) : value;
            }
        }

        var changed = _hardwareChanged || _withoutValue.Values.Any(item => item.Sensor.Value is { } value && SensorMapping.IsValue(item.Raw, value));
        if (!changed && now >= _nextHardwareCheck)
        {
            _nextHardwareCheck = now + (long)HardwareCheckInterval.TotalMilliseconds;
            changed = !Walk().Select(item => item.Identifier.ToString()).SequenceEqual(_walked.Select(item => item.Identifier.ToString()));
        }

        return !changed;
    }

    public void Dispose()
    {
        if (!_isOpen)
        {
            return;
        }

        _isOpen = false;
        try
        {
            _computer.Close();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // closing never ends ThixSense (the hub disposes its source on the way out)
            Log.Warning($"LibreHardwareMonitor did not close cleanly: {exception.Message}");
        }
    }

    private static long IntervalOf(HardwareType type) => type switch
    {
        HardwareType.Storage or HardwareType.Battery => 5_000,
        HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Motherboard or HardwareType.Memory => 2_000,
        _ => 0,
    };

    private static RawSensor ToRaw(ISensor sensor) =>
        new(sensor.Identifier.ToString(), sensor.Hardware.Identifier.ToString(), sensor.Name, sensor.SensorType.ToString(), sensor.Index);

    private static bool HasValue(ISensor sensor, RawSensor raw) => sensor.Value is { } value && SensorMapping.IsValue(raw, value);

    /// <summary>The hardware, parents first (sub-hardware such as the SuperIO chip of the mainboard is updated on its own).</summary>
    private List<IHardware> Walk()
    {
        var list = new List<IHardware>();
        void Add(IHardware hardware)
        {
            list.Add(hardware);
            foreach (var sensor in hardware.Sensors)
            {
                sensor.ValuesTimeWindow = TimeSpan.Zero;
            }

            foreach (var sub in hardware.SubHardware)
            {
                Add(sub);
            }
        }

        try
        {
            foreach (var hardware in _computer.Hardware)
            {
                Add(hardware);
            }
        }
        catch (InvalidOperationException)
        {
            // LHM changed its lists meanwhile (a foreign thread added hardware): the next walk sees it
            _hardwareChanged = true;
        }

        return list;
    }

    private void UpdateSafely(IHardware hardware)
    {
        var key = hardware.Identifier.ToString();
        if (hardware.HardwareType == HardwareType.Storage && key.StartsWith("/hdd/", StringComparison.Ordinal)
                                                          && SensorMapping.DriveNumberOf(key) is { } number
                                                          && !_hardDisks.MayQuery(number, Environment.TickCount64))
        {
            // a hard disk that is idle or spun down is not woken: its last values stay
            return;
        }

        try
        {
            hardware.Update();
            _failures.Succeeded(key);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // a broken device never stops the others
            _failures.Failed(key, $"{exception.GetType().Name}: {exception.Message}");
        }
    }
}
