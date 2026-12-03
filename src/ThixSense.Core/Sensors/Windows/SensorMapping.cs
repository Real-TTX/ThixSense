using System.Globalization;
using System.Text.RegularExpressions;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>How a sensor that ThixSense computes from others gets its value.</summary>
internal enum DerivedKind
{
    /// <summary>The mean of the inputs that have a value (the average clock of the cores).</summary>
    Average,

    /// <summary>The first input in percent of the second (GPU memory used of total).</summary>
    Percent,
}

/// <summary>A sensor LibreHardwareMonitor does not have on this hardware but ThixSense computes from its other sensors.</summary>
internal sealed record DerivedSensor(RawSensor Sensor, DerivedKind Kind, IReadOnlyList<string> Inputs);

/// <summary>The catalog for the hub and the sensors it computes after every poll.</summary>
internal sealed record MappedCatalog(SensorCatalog Catalog, IReadOnlyList<DerivedSensor> Derived);

/// <summary>
/// LibreHardwareMonitor's world in ThixSense's words – pure functions (no hardware, no system call), the same for LHM in this process, for the
/// sensor service and for ThixSense's own readers: hardware and sensor types → <see cref="HardwareKind"/> / <see cref="SensorKind"/>, the order
/// of the sensors, German names of the frequent sensors, the sensors computed from others (the average clock of the cores, GPU memory in
/// percent) and the roles (DESIGN: the few sensors that mean the same on every computer; at most one sensor per role).
/// </summary>
internal static partial class SensorMapping
{
    /// <summary>The name LibreHardwareMonitor gives the average clock of the cores (ThixSense computes it where LHM has none).</summary>
    public const string AverageClockName = "Cores (Average)";

    private static readonly Dictionary<string, string> GermanNames = new(StringComparer.Ordinal)
    {
        ["CPU Total"] = "CPU gesamt",
        ["CPU Core Max"] = "Kern maximal",
        ["Core Max"] = "Kern maximal",
        ["Core Average"] = "Kerne (Durchschnitt)",
        [AverageClockName] = "Kerne (Durchschnitt)",
        ["Cores (Average Effective)"] = "Kerne (Durchschnitt, effektiv)",
        ["Bus Speed"] = "Bustakt",
        ["Memory"] = "Speicher",
        ["Memory Used"] = "Belegt",
        ["Memory Available"] = "Verfügbar",
        ["GPU Core"] = "GPU-Kern",
        ["GPU Memory"] = "GPU-Speicher",
        ["GPU Memory Used"] = "GPU-Speicher belegt",
        ["GPU Memory Free"] = "GPU-Speicher frei",
        ["GPU Memory Total"] = "GPU-Speicher gesamt",
        ["GPU Memory Controller"] = "GPU-Speichercontroller",
        ["GPU Hot Spot"] = "GPU-Hotspot",
        ["GPU Package"] = "GPU-Paket",
        ["GPU Fan"] = "GPU-Lüfter",
        ["GPU SoC"] = "GPU-SoC",
        ["Fullscreen FPS"] = "Vollbild-FPS",
        ["Network Utilization"] = "Auslastung",
        ["Data Uploaded"] = "Gesendet",
        ["Data Downloaded"] = "Empfangen",
        ["Upload Speed"] = "Upload",
        ["Download Speed"] = "Download",
        ["Temperature"] = "Temperatur",
        ["Composite Temperature"] = "Temperatur",
        ["Warning Temperature"] = "Warnschwelle",
        ["Critical Temperature"] = "Kritische Schwelle",
        ["Life"] = "Restlebensdauer",
        ["Data Read"] = "Gelesen",
        ["Data Written"] = "Geschrieben",
        ["Power On Count"] = "Einschaltvorgänge",
        ["Power On Hours"] = "Betriebsstunden",
        ["Used Space"] = "Belegter Speicherplatz",
        ["Free Space"] = "Freier Speicherplatz",
        ["Total Space"] = "Gesamtgröße",
        ["Read Activity"] = "Leseaktivität",
        ["Write Activity"] = "Schreibaktivität",
        ["Total Activity"] = "Aktivität",
        ["Read Rate"] = "Lesen",
        ["Write Rate"] = "Schreiben",
        ["Charge Level"] = "Ladestand",
        ["Degradation Level"] = "Verschleiß",
        ["Designed Capacity"] = "Nennkapazität",
        ["Fully-Charged Capacity"] = "Volle Ladekapazität",
        ["Remaining Capacity"] = "Restkapazität",
        ["Charge/Discharge Rate"] = "Lade-/Entladeleistung",
        ["Charge/Discharge Current"] = "Lade-/Entladestrom",
        ["Voltage"] = "Spannung",
        ["Remaining Time (Estimated)"] = "Restlaufzeit (geschätzt)",
        ["Battery Temperature"] = "Akkutemperatur",
        ["Total Memory"] = "Arbeitsspeicher",
        ["Virtual Memory"] = "Virtueller Speicher",
    };

    /// <summary>The kind of a hardware type of LibreHardwareMonitor ("Cpu", "GpuNvidia", "SuperIO" …).</summary>
    public static HardwareKind HardwareKindOf(string hardwareType) => hardwareType switch
    {
        "Cpu" => HardwareKind.Cpu,
        "GpuNvidia" or "GpuAmd" or "GpuIntel" => HardwareKind.Gpu,
        "Memory" => HardwareKind.Memory,
        "Motherboard" or "SuperIO" or "EmbeddedController" => HardwareKind.Motherboard,
        "Storage" => HardwareKind.Storage,
        "Network" => HardwareKind.Network,
        "Battery" => HardwareKind.Battery,
        "Cooler" => HardwareKind.Cooler,
        "Psu" or "PowerMonitor" => HardwareKind.PowerSupply,
        _ => HardwareKind.Controller,
    };

    /// <summary>
    /// The kind of a sensor type of LibreHardwareMonitor; null for the types ThixSense does not show (Timing in ns, Conductivity in µS/cm – the
    /// model has no unit for them). LHM's units are ThixSense's base units (°C, %, MHz, W, V, A, RPM, L/h, GB, MB, B/s, mWh, Hz, s, dBA).
    /// </summary>
    public static SensorKind? SensorKindOf(string sensorType) => sensorType switch
    {
        "Temperature" => SensorKind.Temperature,
        "Load" => SensorKind.Load,
        "Clock" => SensorKind.Clock,
        "Power" => SensorKind.Power,
        "Voltage" => SensorKind.Voltage,
        "Current" => SensorKind.Current,
        "Fan" => SensorKind.Fan,
        "Flow" => SensorKind.Flow,
        "Control" => SensorKind.Control,
        "Level" => SensorKind.Level,
        "Data" => SensorKind.Data,
        "SmallData" => SensorKind.SmallData,
        "Throughput" => SensorKind.Throughput,
        "Energy" => SensorKind.Energy,
        "Frequency" => SensorKind.Frequency,
        "Factor" => SensorKind.Factor,
        "TimeSpan" => SensorKind.TimeSpan,
        "Humidity" => SensorKind.Humidity,
        "Noise" => SensorKind.Noise,
        _ => null,
    };

    /// <summary>Whether a reading is a value: finite, and not LHM's "-1" of a frame counter without a full-screen program.</summary>
    public static bool IsValue(RawSensor sensor, double value) =>
        double.IsFinite(value) && !(value < 0 && sensor.Type == "Factor" && sensor.Name.Contains("FPS", StringComparison.Ordinal));

    /// <summary>
    /// Whether a sensor of LibreHardwareMonitor goes into the catalog. A sensor another reader fills (<paramref name="filled"/>: CPU power and
    /// clocks from Windows' counters) always; without rights (<paramref name="limited"/>) the CPU keeps only its loads – its temperatures, clocks,
    /// power and voltages are 0, empty or the fake 1.55 V of the VID formula then; every other sensor when it gives a value.
    /// </summary>
    public static bool ShowSensor(string hardwareType, RawSensor sensor, bool hasValue, bool limited, bool filled)
    {
        if (filled)
        {
            return true;
        }

        if (limited && hardwareType == "Cpu")
        {
            return sensor.Type == "Load" && hasValue;
        }

        return hasValue;
    }

    /// <summary>The order of a sensor within its hardware: by kind (temperatures first, as in the model), then LHM's index.</summary>
    public static int OrderOf(SensorKind kind, int index) => (int)kind * 10_000 + Math.Clamp(index, 0, 9_999);

    /// <summary>The German name of a frequent LHM name; other names stay as LHM gives them ("Core #3", "Package", "D3D 3D").</summary>
    public static string GermanName(string name)
    {
        if (GermanNames.TryGetValue(name, out var german))
        {
            return german;
        }

        var numbered = NumberedTemperature().Match(name);
        return numbered.Success ? $"Temperatur #{numbered.Groups[1].Value}" : name;
    }

    /// <summary>The adapter GUID of LHM's network hardware ("/nic/%7B68E8…%7D" → {68E8…}); null for other hardware.</summary>
    public static Guid? NetworkAdapterOf(string hardwareKey)
    {
        const string prefix = "/nic/";
        if (!hardwareKey.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        return Guid.TryParse(Uri.UnescapeDataString(hardwareKey[prefix.Length..]), out var guid) ? guid : null;
    }

    /// <summary>The Windows disk number of LHM's storage hardware ("/nvme/0", "/ssd/2", "/hdd/1"); null for other hardware.</summary>
    public static int? DriveNumberOf(string hardwareKey)
    {
        var match = DriveKey().Match(hardwareKey);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Whether a clock is the clock of one core ("Core #3", "P-Core #1", "E-Core #4" – not "Core #3 (Effective)").</summary>
    public static bool IsCoreClock(RawSensor sensor) => sensor.Type == "Clock" && CoreName().IsMatch(sensor.Name);

    /// <summary>The number of a core sensor ("Core #3" → 3, "P-Core #1" → 1); null for other names.</summary>
    public static int? CoreNumberOf(string name)
    {
        var match = CoreName().Match(name);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// The sensors ThixSense computes where LHM has none: the average clock of the cores ("Cores (Average)": AMD has it, Intel not) and the
    /// GPU memory in percent ("GPU Memory": NVIDIA has it, an integrated Radeon only used and total).
    /// </summary>
    public static IReadOnlyList<DerivedSensor> DerivedSensors(RawCatalog raw)
    {
        var derived = new List<DerivedSensor>();
        foreach (var hardware in raw.Hardware)
        {
            var sensors = raw.Sensors.Where(sensor => sensor.HardwareKey == hardware.Key).ToList();
            if (hardware.Type == "Cpu" && !sensors.Any(sensor => sensor.Type == "Clock" && sensor.Name == AverageClockName))
            {
                var cores = sensors.Where(IsCoreClock).Select(sensor => sensor.Key).ToList();
                if (cores.Count > 0)
                {
                    derived.Add(new DerivedSensor(new RawSensor($"{hardware.Key}/clock/average", hardware.Key, AverageClockName, "Clock", 9_999),
                        DerivedKind.Average, cores));
                }
            }

            if (HardwareKindOf(hardware.Type) == HardwareKind.Gpu && !sensors.Any(sensor => sensor.Type == "Load" && sensor.Name == "GPU Memory"))
            {
                var used = sensors.FirstOrDefault(sensor => sensor.Type == "SmallData" && sensor.Name == "GPU Memory Used");
                var total = sensors.FirstOrDefault(sensor => sensor.Type == "SmallData" && sensor.Name == "GPU Memory Total");
                if (used is not null && total is not null)
                {
                    derived.Add(new DerivedSensor(new RawSensor($"{hardware.Key}/load/memory", hardware.Key, "GPU Memory", "Load", 9_999),
                        DerivedKind.Percent, [used.Key, total.Key]));
                }
            }
        }

        return derived;
    }

    /// <summary>Computes the derived sensors from the values of this poll (left out when their inputs have no value).</summary>
    public static void ApplyDerived(IReadOnlyList<DerivedSensor> derived, IDictionary<string, double> values)
    {
        foreach (var sensor in derived)
        {
            var inputs = sensor.Inputs.Select(key => values.TryGetValue(key, out var value) ? value : double.NaN).ToList();
            var value = sensor.Kind switch
            {
                DerivedKind.Average => inputs.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Average(),
                _ => inputs.Count == 2 && inputs[1] > 0 ? 100 * inputs[0] / inputs[1] : double.NaN,
            };
            if (double.IsFinite(value))
            {
                values[sensor.Sensor.Key] = value;
            }
        }
    }

    /// <summary>
    /// The catalog of the hub: hardware ordered by kind (children right after their parent), sensors with their kind, German name, order and role;
    /// the derived sensors added. Sensors of a type ThixSense does not show and sensors of unknown hardware are left out.
    /// </summary>
    public static MappedCatalog Build(RawCatalog raw, RoleContext context, long version)
    {
        var derived = DerivedSensors(raw);
        var complete = raw with { Sensors = [.. raw.Sensors, .. derived.Select(sensor => sensor.Sensor)] };
        var roles = AssignRoles(complete, context);
        var hardwareKeys = complete.Hardware.Select(hardware => hardware.Key).ToHashSet();

        var hardware = OrderHardware(complete.Hardware)
            .Select(item => new HardwareInfo(item.Key, GermanName(item.Name), HardwareKindOf(item.Type),
                item.ParentKey is { } parent && hardwareKeys.Contains(parent) ? parent : null))
            .ToList();
        var sensors = new List<SensorInfo>();
        foreach (var sensor in complete.Sensors)
        {
            if (SensorKindOf(sensor.Type) is not { } kind || !hardwareKeys.Contains(sensor.HardwareKey))
            {
                continue;
            }

            sensors.Add(new SensorInfo(sensor.Key, sensor.HardwareKey, GermanName(sensor.Name), kind, roles.GetValueOrDefault(sensor.Key),
                OrderOf(kind, sensor.Index)));
        }

        return new MappedCatalog(new SensorCatalog(hardware, sensors, version), derived);
    }

    /// <summary>
    /// The roles (key → role; at most one sensor per role). CPU: the package temperature ("Core (Tctl/Tdie)", "CPU Package" …), "CPU Total",
    /// "Package" power, the average clock. GPU: the dedicated card first (NVIDIA, AMD, Intel; integrated last) – core temperature, core load,
    /// package power, memory load. Memory: "/ram" load and used. Drive: the system drive's temperature and activity. Network: the adapter of
    /// the default route. Battery: charge level and rate. The first CPU fan of the mainboard, the mainboard temperature, the power supply's total.
    /// </summary>
    public static IReadOnlyDictionary<string, SensorRole> AssignRoles(RawCatalog raw, RoleContext context)
    {
        var roles = new Dictionary<string, SensorRole>();
        void Set(SensorRole role, RawSensor? sensor)
        {
            if (sensor is not null && !roles.ContainsKey(sensor.Key))
            {
                roles[sensor.Key] = role;
            }
        }

        var sensorsOf = raw.Sensors.GroupBy(sensor => sensor.HardwareKey).ToDictionary(group => group.Key, group => group.ToList());
        IReadOnlyList<RawSensor> Of(RawHardware? hardware, string type) =>
            hardware is not null && sensorsOf.TryGetValue(hardware.Key, out var list) ? list.Where(sensor => sensor.Type == type).ToList() : [];
        RawSensor? Named(IReadOnlyList<RawSensor> sensors, params string[] names) =>
            names.Select(name => sensors.FirstOrDefault(sensor => sensor.Name == name)).FirstOrDefault(sensor => sensor is not null);

        var cpu = raw.Hardware.FirstOrDefault(hardware => hardware.Type == "Cpu");
        var cpuTemperatures = Of(cpu, "Temperature");
        Set(SensorRole.CpuTemperature, Named(cpuTemperatures, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Core (Tdie)", "Core Max") ?? cpuTemperatures.FirstOrDefault());
        Set(SensorRole.CpuLoad, Named(Of(cpu, "Load"), "CPU Total") ?? Of(cpu, "Load").FirstOrDefault());
        Set(SensorRole.CpuPower, Named(Of(cpu, "Power"), "Package", "CPU Package"));
        Set(SensorRole.CpuClock, Named(Of(cpu, "Clock"), AverageClockName));

        var gpu = raw.Hardware.Where(hardware => HardwareKindOf(hardware.Type) == HardwareKind.Gpu)
            .OrderBy(GpuPreference)
            .FirstOrDefault();
        var gpuTemperatures = Of(gpu, "Temperature");
        Set(SensorRole.GpuTemperature, Named(gpuTemperatures, "GPU Core", "GPU Hot Spot") ?? gpuTemperatures.FirstOrDefault());
        Set(SensorRole.GpuLoad, Named(Of(gpu, "Load"), "GPU Core", "D3D 3D"));
        Set(SensorRole.GpuPower, Named(Of(gpu, "Power"), "GPU Package", "GPU Power", "GPU PPT", "GPU Core"));
        Set(SensorRole.GpuMemoryLoad, Named(Of(gpu, "Load"), "GPU Memory"));

        var memory = raw.Hardware.FirstOrDefault(hardware => hardware.Key == "/ram") ?? raw.Hardware.FirstOrDefault(hardware => hardware.Type == "Memory");
        Set(SensorRole.MemoryLoad, Named(Of(memory, "Load"), "Memory"));
        Set(SensorRole.MemoryUsed, Named(Of(memory, "Data"), "Memory Used"));

        var drives = raw.Hardware.Where(hardware => hardware.Type == "Storage").ToList();
        var systemDrive = drives.FirstOrDefault(hardware => context.SystemDriveNumber is { } number && DriveNumberOf(hardware.Key) == number) ?? drives.FirstOrDefault();
        var driveTemperatures = Of(systemDrive, "Temperature");
        Set(SensorRole.DriveTemperature, Named(driveTemperatures, "Composite Temperature", "Temperature") ?? driveTemperatures.FirstOrDefault());
        Set(SensorRole.DriveActivity, Named(Of(systemDrive, "Load"), "Total Activity"));

        var adapters = raw.Hardware.Where(hardware => hardware.Type == "Network").ToList();
        var adapter = adapters.FirstOrDefault(hardware => context.PrimaryNetworkAdapter is { } primary && NetworkAdapterOf(hardware.Key) == primary) ?? adapters.FirstOrDefault();
        Set(SensorRole.NetworkDownload, Named(Of(adapter, "Throughput"), "Download Speed"));
        Set(SensorRole.NetworkUpload, Named(Of(adapter, "Throughput"), "Upload Speed"));

        var battery = raw.Hardware.FirstOrDefault(hardware => hardware.Type == "Battery");
        Set(SensorRole.BatteryCharge, Named(Of(battery, "Level"), "Charge Level"));
        Set(SensorRole.BatteryPower, Named(Of(battery, "Power"), "Charge/Discharge Rate"));

        var board = raw.Hardware.Where(hardware => hardware.Type is "SuperIO" or "EmbeddedController" or "Motherboard").ToList();
        var boardFans = board.SelectMany(hardware => Of(hardware, "Fan")).ToList();
        var coolerFans = raw.Hardware.Where(hardware => hardware.Type == "Cooler").SelectMany(hardware => Of(hardware, "Fan")).ToList();
        Set(SensorRole.FanSpeed, boardFans.FirstOrDefault(sensor => sensor.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
                                 ?? boardFans.FirstOrDefault() ?? coolerFans.FirstOrDefault());

        var boardTemperatures = board.SelectMany(hardware => Of(hardware, "Temperature")).ToList();
        Set(SensorRole.MotherboardTemperature, boardTemperatures.FirstOrDefault(sensor => sensor.Name.Contains("Motherboard", StringComparison.OrdinalIgnoreCase)
                                                                                          || sensor.Name.Contains("System", StringComparison.OrdinalIgnoreCase))
                                               ?? boardTemperatures.FirstOrDefault());

        var supplies = raw.Hardware.Where(hardware => hardware.Type == "Psu").SelectMany(hardware => Of(hardware, "Power")).ToList();
        Set(SensorRole.SystemPower, supplies.FirstOrDefault(sensor => sensor.Name.Contains("Total", StringComparison.OrdinalIgnoreCase)
                                                                      || sensor.Name.Contains("Out", StringComparison.Ordinal))
                                    ?? supplies.FirstOrDefault());
        return roles;
    }

    /// <summary>A dedicated graphics card before an integrated one: NVIDIA, AMD, Intel discrete, then integrated.</summary>
    private static int GpuPreference(RawHardware gpu)
    {
        if (gpu.Key.Contains("integrated", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        return gpu.Type switch
        {
            "GpuNvidia" => 0,
            "GpuAmd" => 1,
            _ => 2,
        };
    }

    /// <summary>Top-level hardware by kind (processor, graphics, memory, mainboard, drives, network, battery …), each followed by its children.</summary>
    private static IEnumerable<RawHardware> OrderHardware(IReadOnlyList<RawHardware> hardware)
    {
        var keys = hardware.Select(item => item.Key).ToHashSet();
        var topLevel = hardware.Where(item => item.ParentKey is null || !keys.Contains(item.ParentKey))
            .Select((item, position) => (Item: item, Position: position))
            .OrderBy(entry => RankOf(HardwareKindOf(entry.Item.Type)))
            .ThenBy(entry => entry.Position)
            .Select(entry => entry.Item);
        foreach (var parent in topLevel)
        {
            foreach (var item in WithChildren(parent, hardware, depth: 0))
            {
                yield return item;
            }
        }
    }

    private static IEnumerable<RawHardware> WithChildren(RawHardware parent, IReadOnlyList<RawHardware> hardware, int depth)
    {
        yield return parent;
        if (depth > 4)
        {
            yield break;
        }

        foreach (var child in hardware.Where(item => item.ParentKey == parent.Key).SelectMany(item => WithChildren(item, hardware, depth + 1)))
        {
            yield return child;
        }
    }

    private static int RankOf(HardwareKind kind) => kind switch
    {
        HardwareKind.Cpu => 0,
        HardwareKind.Gpu => 1,
        HardwareKind.Memory => 2,
        HardwareKind.Motherboard => 3,
        HardwareKind.Storage => 4,
        HardwareKind.Network => 5,
        HardwareKind.Battery => 6,
        HardwareKind.Cooler => 7,
        HardwareKind.Controller => 8,
        HardwareKind.PowerSupply => 9,
        _ => 10,
    };

    [GeneratedRegex(@"^(?:[PE]-)?Core #(\d+)$")]
    private static partial Regex CoreName();

    [GeneratedRegex(@"^/(?:nvme|ssd|hdd)/(\d+)$")]
    private static partial Regex DriveKey();

    [GeneratedRegex(@"^Temperature #(\d+)$")]
    private static partial Regex NumberedTemperature();
}
