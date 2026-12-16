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

    /// <summary>The input when it is positive, else 0 (the battery's charging power from its signed power).</summary>
    PositivePart,

    /// <summary>The amount of the input when it is negative, else 0 (the battery's discharging power from its signed power).</summary>
    NegativePart,
}

/// <summary>A sensor LibreHardwareMonitor does not have on this hardware but ThixSense computes from its other sensors.</summary>
internal sealed record DerivedSensor(RawSensor Sensor, DerivedKind Kind, IReadOnlyList<string> Inputs);

/// <summary>
/// The catalog for the hub, the sensors it computes after every poll and the values it scales into the base unit of their kind (key → factor:
/// the drives' power-on hours become seconds).
/// </summary>
internal sealed record MappedCatalog(SensorCatalog Catalog, IReadOnlyList<DerivedSensor> Derived, IReadOnlyDictionary<string, double> Scales);

/// <summary>
/// LibreHardwareMonitor's world in ThixSense's words – pure functions (no hardware, no system call), the same for LHM in this process, for the
/// sensor service and for ThixSense's own readers: hardware and sensor types → <see cref="HardwareKind"/> / <see cref="SensorKind"/>, the order
/// of the sensors, German names (only the shown name: <see cref="RawSensor.Name"/> stays LHM's, the keys too), the sensors computed from others
/// (the average clock of the cores, GPU memory in percent, the battery's charging and discharging power) and the roles (DESIGN: the few sensors
/// that mean the same on every computer; at most one sensor per role).
/// </summary>
internal static partial class SensorMapping
{
    /// <summary>The name LibreHardwareMonitor gives the average clock of the cores (ThixSense computes it where LHM has none).</summary>
    public const string AverageClockName = "Cores (Average)";

    /// <summary>The names of ThixSense's sensors of the battery's charging and discharging power (computed from LHM's signed power).</summary>
    public const string DischargePowerName = "Discharge Power";

    public const string ChargePowerName = "Charge Power";

    private const double SecondsPerHour = 3600;

    private static readonly Dictionary<string, string> GermanNames = new(StringComparer.Ordinal)
    {
        ["CPU Total"] = "CPU gesamt",
        ["CPU Core"] = "CPU-Kern",
        ["CPU Core Max"] = "Kern maximal",
        ["Core Max"] = "Kern maximal",
        ["Core Average"] = "Kerne (Durchschnitt)",
        [AverageClockName] = "Kerne (Durchschnitt)",
        ["Cores (Average Effective)"] = "Kerne (Durchschnitt, effektiv)",
        ["CCDs Max (Tdie)"] = "CCDs maximal (Tdie)",
        ["CCDs Average (Tdie)"] = "CCDs Durchschnitt (Tdie)",
        ["Package"] = "Paket",
        ["CPU Package"] = "CPU-Paket",
        ["CPU Cores"] = "CPU-Kerne",
        ["CPU Graphics"] = "CPU-Grafik",
        ["CPU Memory"] = "CPU-Speicher",
        ["CPU Platform"] = "CPU-Plattform",
        ["CPU System Agent"] = "CPU-Systemagent",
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
        ["GPU Memory Junction"] = "GPU-Speicher (Junction)",
        ["GPU Hot Spot"] = "GPU-Hotspot",
        ["GPU Package"] = "GPU-Paket",
        ["GPU Power"] = "GPU-Leistung",
        ["GPU Board Power"] = "GPU-Platine",
        ["GPU Total"] = "GPU gesamt",
        ["GPU Fan"] = "GPU-Lüfter",
        ["GPU SoC"] = "GPU-SoC",
        ["GPU VR SoC"] = "GPU-Spannungswandler SoC",
        ["GPU VR VDDC"] = "GPU-Spannungswandler VDDC",
        ["GPU VR MVDD"] = "GPU-Spannungswandler MVDD",
        ["GPU Liquid"] = "GPU-Flüssigkeit",
        ["GPU PLX"] = "GPU-PLX-Brücke",
        ["GPU Shader"] = "GPU-Shader",
        ["GPU Bus"] = "GPU-Bus",
        ["GPU Video Engine"] = "GPU-Video-Engine",
        ["GPU PCIe Rx"] = "GPU-PCIe empfangen",
        ["GPU PCIe Tx"] = "GPU-PCIe gesendet",
        ["D3D Dedicated Memory Used"] = "D3D dedizierter Speicher belegt",
        ["D3D Dedicated Memory Free"] = "D3D dedizierter Speicher frei",
        ["D3D Dedicated Memory Total"] = "D3D dedizierter Speicher gesamt",
        ["D3D Shared Memory Used"] = "D3D gemeinsamer Speicher belegt",
        ["D3D Shared Memory Free"] = "D3D gemeinsamer Speicher frei",
        ["D3D Shared Memory Total"] = "D3D gemeinsamer Speicher gesamt",
        ["D3D Copy"] = "D3D Kopieren",
        ["D3D Video Decode"] = "D3D Videodekodierung",
        ["D3D Video Encode"] = "D3D Videokodierung",
        ["D3D Video Processing"] = "D3D Videoverarbeitung",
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
        // LHM renames the battery's power and current at every update ("Charge Rate" / "Discharge Rate" / "Charge/Discharge Rate"): one name for all
        ["Charge/Discharge Rate"] = "Lade-/Entladeleistung",
        ["Charge Rate"] = "Lade-/Entladeleistung",
        ["Discharge Rate"] = "Lade-/Entladeleistung",
        ["Charge/Discharge Current"] = "Lade-/Entladestrom",
        ["Charge Current"] = "Lade-/Entladestrom",
        ["Discharge Current"] = "Lade-/Entladestrom",
        [DischargePowerName] = "Entladeleistung",
        [ChargePowerName] = "Ladeleistung",
        ["Voltage"] = "Spannung",
        ["Remaining Time (Estimated)"] = "Restlaufzeit (geschätzt)",
        ["Battery Temperature"] = "Akkutemperatur",
        ["Total Memory"] = "Arbeitsspeicher",
        ["Virtual Memory"] = "Virtueller Speicher",
    };

    /// <summary>
    /// The English names that differ from LHM's own: the battery's power and current, which LHM renames at every update – one name for all, as in German.
    /// </summary>
    private static readonly Dictionary<string, string> EnglishNames = new(StringComparer.Ordinal)
    {
        ["Charge Rate"] = "Charge/Discharge Rate",
        ["Discharge Rate"] = "Charge/Discharge Rate",
        ["Charge Current"] = "Charge/Discharge Current",
        ["Discharge Current"] = "Charge/Discharge Current",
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

    /// <summary>
    /// The kind of a sensor where LHM's type is not its unit: the drives' power-on hours ("Factor" in hours) are a time span – in seconds, the base
    /// unit (<see cref="ScaleOf"/>). Power cycles and unsafe shutdowns stay counts ("Factor").
    /// </summary>
    public static SensorKind? SensorKindOf(string hardwareType, RawSensor sensor) =>
        IsPowerOnHours(hardwareType, sensor) ? SensorKind.TimeSpan : SensorKindOf(sensor.Type);

    /// <summary>The factor that turns a sensor's value into the base unit of its kind (power-on hours → seconds); 1 for every other sensor.</summary>
    public static double ScaleOf(string hardwareType, RawSensor sensor) => IsPowerOnHours(hardwareType, sensor) ? SecondsPerHour : 1;

    /// <summary>
    /// The German name of an LHM name: frequent names from a table ("CPU Total" → "CPU gesamt", "Package" → "Paket"), the numbered names by their
    /// pattern ("CPU Core #3" → "Kern 3", "CPU Core #3 Thread #2" → "Kern 3 · Thread 2", "P-Core #1" → "P-Kern 1", "Core #1 (SMU)" → "Kern 1 (SMU)",
    /// "Core (Tctl/Tdie)" → "Kern (Tctl/Tdie)", "Temperature #2" → "Temperatur #2"); rare names stay as LHM gives them ("D3D 3D").
    /// </summary>
    public static string GermanName(string name)
    {
        if (IsGerman && GermanNames.TryGetValue(name, out var german))
        {
            return german;
        }

        if (!IsGerman && EnglishNames.TryGetValue(name, out var english))
        {
            return english;
        }

        if (IsGerman && NumberedTemperature().Match(name) is { Success: true } numbered)
        {
            return $"Temperatur #{numbered.Groups[1].Value}";
        }

        if (CoreThreadName().Match(name) is { Success: true } thread)
        {
            return ThreadName(int.Parse(thread.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(thread.Groups[2].Value, CultureInfo.InvariantCulture));
        }

        if (AnyCoreName().Match(name) is { Success: true } core)
        {
            var prefix = core.Groups[1].Success ? $"{core.Groups[1].Value}-" : "";
            var suffix = core.Groups[3].Success ? $" {CoreSuffix(core.Groups[3].Value)}" : "";
            return $"{prefix}{T("Kern", "Core")} {core.Groups[2].Value}{suffix}";
        }

        return CoreDetailName().Match(name) is { Success: true } detail ? $"{T("Kern", "Core")} ({detail.Groups[1].Value})" : name;
    }

    /// <summary>
    /// LHM gives the battery's power and current as amounts and says the direction in the name it sets at every update ("Charge Rate",
    /// "Discharge Rate", "Charge/Discharge Rate" at 0): signed here – positive while charging, negative while discharging.
    /// </summary>
    public static double SignedBatteryValue(string currentName, double value) =>
        currentName.StartsWith("Discharge", StringComparison.Ordinal) ? -Math.Abs(value) : Math.Abs(value);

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

            // the battery's signed power (LHM's sensor, whatever name it had at the discovery): discharging and charging power, both ≥ 0 – as on a Mac
            if (hardware.Type == "Battery" && sensors.FirstOrDefault(sensor => sensor.Type == "Power") is { } power)
            {
                derived.Add(new DerivedSensor(new RawSensor($"{hardware.Key}/power/discharge", hardware.Key, DischargePowerName, "Power", power.Index),
                    DerivedKind.NegativePart, [power.Key]));
                derived.Add(new DerivedSensor(new RawSensor($"{hardware.Key}/power/charge", hardware.Key, ChargePowerName, "Power", power.Index),
                    DerivedKind.PositivePart, [power.Key]));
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
                DerivedKind.PositivePart => inputs[0] > 0 ? inputs[0] : double.IsFinite(inputs[0]) ? 0 : double.NaN,
                DerivedKind.NegativePart => inputs[0] < 0 ? -inputs[0] : double.IsFinite(inputs[0]) ? 0 : double.NaN,
                _ => inputs.Count == 2 && inputs[1] > 0 ? 100 * inputs[0] / inputs[1] : double.NaN,
            };
            if (double.IsFinite(value))
            {
                values[sensor.Sensor.Key] = value;
            }
        }
    }

    /// <summary>Turns the values of this poll into the base unit of their kind (<see cref="MappedCatalog.Scales"/>).</summary>
    public static void ApplyScales(IReadOnlyDictionary<string, double> scales, IDictionary<string, double> values)
    {
        foreach (var (key, factor) in scales)
        {
            if (values.TryGetValue(key, out var value))
            {
                values[key] = value * factor;
            }
        }
    }

    /// <summary>
    /// The catalog of the hub: hardware ordered by kind (children right after their parent), sensors with their kind, German name, order and role;
    /// the derived sensors added, the scales of the values whose unit differs. Sensors of a type ThixSense does not show and sensors of unknown
    /// hardware are left out.
    /// </summary>
    public static MappedCatalog Build(RawCatalog raw, RoleContext context, long version)
    {
        var derived = DerivedSensors(raw);
        var complete = raw with { Sensors = [.. raw.Sensors, .. derived.Select(sensor => sensor.Sensor)] };
        var roles = AssignRoles(complete, context);
        var typeOf = complete.Hardware.GroupBy(hardware => hardware.Key).ToDictionary(group => group.Key, group => group.First().Type);
        var names = SpecialNames(complete, context, roles);

        var hardware = OrderHardware(complete.Hardware)
            .Select(item => new HardwareInfo(item.Key, GermanName(item.Name), HardwareKindOf(item.Type),
                item.ParentKey is { } parent && typeOf.ContainsKey(parent) ? parent : null))
            .ToList();
        var sensors = new List<SensorInfo>();
        var scales = new Dictionary<string, double>();
        foreach (var sensor in complete.Sensors)
        {
            if (!typeOf.TryGetValue(sensor.HardwareKey, out var hardwareType) || SensorKindOf(hardwareType, sensor) is not { } kind)
            {
                continue;
            }

            if (ScaleOf(hardwareType, sensor) is var scale && scale != 1)
            {
                scales[sensor.Key] = scale;
            }

            sensors.Add(new SensorInfo(sensor.Key, sensor.HardwareKey, names.GetValueOrDefault(sensor.Key) ?? GermanName(sensor.Name), kind,
                roles.GetValueOrDefault(sensor.Key), OrderOf(kind, sensor.Index)));
        }

        return new MappedCatalog(new SensorCatalog(hardware, sensors, version), derived, scales);
    }

    /// <summary>
    /// The names that need more than the sensor's own name: the per-thread loads of a CPU whose threads LHM took for cores ("CPU Core #1" …
    /// "#32" on 16 cores) – named by Windows' topology "Kern k · Thread t" (logical processor = LHM's index − 2), without it "Thread n" – and the
    /// SoC temperature of an integrated AMD GPU that stands for its GPU temperature ("GPU-SoC", not a voltage regulator).
    /// </summary>
    private static Dictionary<string, string> SpecialNames(RawCatalog raw, RoleContext context, IReadOnlyDictionary<string, SensorRole> roles)
    {
        var names = new Dictionary<string, string>();
        var cpus = raw.Hardware.Where(hardware => hardware.Type == "Cpu").ToList();
        foreach (var cpu in cpus)
        {
            var sensors = raw.Sensors.Where(sensor => sensor.HardwareKey == cpu.Key).ToList();
            var loads = sensors.Where(sensor => sensor.Type == "Load" && SingleCoreLoadName().IsMatch(sensor.Name)).ToList();
            var processors = cpus.Count == 1 ? context.Processors : null;
            var cores = processors is { Count: > 0 } ? processors.Values.Select(processor => processor.Core).Distinct().Count() : sensors.Count(IsCoreClock);
            if (cores == 0 || loads.Count <= cores)
            {
                continue;
            }

            foreach (var load in loads)
            {
                names[load.Key] = processors is not null && processors.TryGetValue(load.Index - 2, out var processor)
                    ? processor.ThreadsOfCore > 1 ? ThreadName(processor.Core, processor.Thread) : $"{T("Kern", "Core")} {processor.Core}"
                    : $"Thread {SingleCoreLoadName().Match(load.Name).Groups[1].Value}";
            }
        }

        var gpuTemperature = roles.FirstOrDefault(role => role.Value == SensorRole.GpuTemperature).Key;
        if (gpuTemperature is not null && raw.Sensors.FirstOrDefault(sensor => sensor.Key == gpuTemperature) is { Name: "GPU VR SoC" or "GPU SoC" })
        {
            names[gpuTemperature] = T("GPU-SoC", "GPU SoC");
        }

        return names;
    }

    private static string ThreadName(int core, int thread) => $"{T("Kern", "Core")} {core} · Thread {thread}";

    private static string CoreSuffix(string suffix) => suffix switch
    {
        "(Effective)" => T("(effektiv)", "(effective)"),
        "Distance to TjMax" => T("(Abstand zu TjMax)", "(distance to TjMax)"),
        _ => suffix,
    };

    private static bool IsPowerOnHours(string hardwareType, RawSensor sensor) =>
        hardwareType == "Storage" && sensor.Type == "Factor" && sensor.Name == "Power On Hours";

    /// <summary>
    /// The roles (key → role; at most one sensor per role). CPU: the package temperature ("Core (Tctl/Tdie)", "CPU Package" …), "CPU Total",
    /// "Package" power, the average clock. GPU: a card with a die temperature first, then NVIDIA, AMD, Intel; integrated last – core temperature
    /// (an APU without one: its SoC temperature), core load, package power (none on an APU: its "GPU Core" power is the whole chip's), memory
    /// load. Memory: "/ram" load and used. Drive: the system drive's temperature and activity. Network: the adapter of the default route.
    /// Battery: charge level and the discharging power. The first CPU fan of the mainboard, the mainboard temperature, the power supply's total.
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

        // a card with a die temperature ("GPU Core" = edge, "GPU Hot Spot") first – an APU's integrated Radeon has none and an AMD key like a
        // card's ("/gpu-amd/0") –, then NVIDIA, AMD, Intel; Intel's integrated graphics last
        bool HasDieTemperature(RawHardware hardware) => Named(Of(hardware, "Temperature"), "GPU Core", "GPU Hot Spot") is not null;
        var gpu = raw.Hardware.Where(hardware => HardwareKindOf(hardware.Type) == HardwareKind.Gpu)
            .OrderBy(hardware => hardware.Key.Contains("integrated", StringComparison.OrdinalIgnoreCase))
            .ThenBy(hardware => !HasDieTemperature(hardware))
            .ThenBy(GpuVendorRank)
            .FirstOrDefault();
        var gpuTemperatures = Of(gpu, "Temperature");
        var dieTemperature = Named(gpuTemperatures, "GPU Core", "GPU Hot Spot");
        var isIntegratedRadeon = gpu is { Type: "GpuAmd" } && dieTemperature is null;
        // without a die temperature (an APU) only the SoC stands in – never a voltage regulator, the memory, the liquid or the PLX bridge
        Set(SensorRole.GpuTemperature, dieTemperature ?? Named(gpuTemperatures, "GPU SoC", "GPU VR SoC"));
        Set(SensorRole.GpuLoad, Named(Of(gpu, "Load"), "GPU Core", "D3D 3D"));
        // an APU's "GPU Core" power is the whole chip's (it reads 30 W at 0 % GPU load): no GPU power there
        Set(SensorRole.GpuPower, isIntegratedRadeon ? null : Named(Of(gpu, "Power"), "GPU Package", "GPU Power", "GPU PPT", "GPU Core"));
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
        // the discharging power ThixSense computes from LHM's signed power (whatever LHM called it at the discovery) – like the Mac's "Entladeleistung"
        Set(SensorRole.BatteryPower, Named(Of(battery, "Power"), DischargePowerName));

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

    /// <summary>Among graphics of the same standing: NVIDIA, AMD, Intel.</summary>
    private static int GpuVendorRank(RawHardware gpu) => gpu.Type switch
    {
        "GpuNvidia" => 0,
        "GpuAmd" => 1,
        _ => 2,
    };

    /// <summary>
    /// Top-level hardware by kind (processor, graphics, memory, mainboard, drives, network, battery …), each followed by its children; the
    /// working memory ("/ram") before the virtual memory ("/vram", which LHM lists first).
    /// </summary>
    private static IEnumerable<RawHardware> OrderHardware(IReadOnlyList<RawHardware> hardware)
    {
        var keys = hardware.Select(item => item.Key).ToHashSet();
        var topLevel = hardware.Where(item => item.ParentKey is null || !keys.Contains(item.ParentKey))
            .Select((item, position) => (Item: item, Position: position))
            .OrderBy(entry => RankOf(HardwareKindOf(entry.Item.Type)))
            .ThenBy(entry => entry.Item.Key == "/vram")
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

    /// <summary>LHM's load of one thread on a core with several ("CPU Core #3 Thread #2").</summary>
    [GeneratedRegex(@"^CPU Core #(\d+) Thread #(\d+)$")]
    private static partial Regex CoreThreadName();

    /// <summary>LHM's load of a core with one thread – or of a thread, when LHM took the threads for cores ("CPU Core #17" on 16 cores).</summary>
    [GeneratedRegex(@"^CPU Core #(\d+)$")]
    private static partial Regex SingleCoreLoadName();

    /// <summary>A sensor of one core: "CPU Core #3", "Core #3", "P-Core #1", "Core #1 (SMU)", "Core #1 (Effective)", "Core #1 VID", "CPU Core #1 Distance to TjMax".</summary>
    [GeneratedRegex(@"^(?:CPU |([PE])-)?Core #(\d+)(?: (.+))?$")]
    private static partial Regex AnyCoreName();

    /// <summary>A sensor of the cores as a whole with a detail: "Core (Tctl/Tdie)", "Core (SVI2 TFN)".</summary>
    [GeneratedRegex(@"^Core \((.+)\)$")]
    private static partial Regex CoreDetailName();
}
