using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors;

/// <summary>The computers the demo can be.</summary>
public enum DemoComputer
{
    /// <summary>"ANNA-PC": AMD Ryzen 9 7950X, NVIDIA GeForce RTX 4080, ASUS ROG STRIX X670E-E (Nuvoton NCT6799D), 64 GB DDR5, two NVMe, 2,5-GbE.</summary>
    Desktop,

    /// <summary>"ANNAS-MACBOOK": MacBook Pro with Apple M3 Pro, 18 GB, 512 GB SSD, Wi-Fi and a battery.</summary>
    MacBook,
}

/// <summary>
/// A simulated computer for the snapshots, the tests and "--demo": every sensor a real one has, with plausible values that move smoothly (slow
/// waves of work for CPU and GPU, temperatures, clocks, power and fans following them, and noise). Deterministic: the values are a function of the
/// time only (<see cref="AppClock"/>, pinned in snapshots and tests) – the same moment gives the same values on every machine. Never touches a
/// real sensor.
/// </summary>
public sealed class DemoSensorSource : ISensorSource
{
    /// <summary>The time the simulation counts from (its waves and the daily counters).</summary>
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly Func<DateTimeOffset> _clock;
    private readonly List<DemoSensor> _sensors = [];
    private readonly List<HardwareInfo> _hardware = [];
    private SensorCatalog? _catalog;

    public DemoSensorSource(DemoComputer computer = DemoComputer.Desktop, Func<DateTimeOffset>? clock = null)
    {
        Computer = computer;
        _clock = clock ?? (() => AppClock.UtcNow);
        if (computer == DemoComputer.MacBook)
        {
            BuildMacBook();
        }
        else
        {
            BuildDesktop();
        }

        Status = new SourceStatus("Demo", SourceState.Full, F("Beispielrechner {0} (simuliert)", "Sample computer {0} (simulated)", ComputerName));
    }

    public DemoComputer Computer { get; }

    /// <summary>"ANNA-PC" or "ANNAS-MACBOOK".</summary>
    public string ComputerName => NameOf(Computer);

    /// <summary>What the demo computer is made of (the page "System" in the demo, the snapshots).</summary>
    public SystemSummary Summary => SummaryOf(Computer);

    public SourceStatus Status { get; }

    /// <summary>How often <see cref="Discover"/> was called (tests).</summary>
    public int DiscoverCount { get; private set; }

    public static string NameOf(DemoComputer computer) => computer == DemoComputer.MacBook ? "ANNAS-MACBOOK" : "ANNA-PC";

    public SensorCatalog Discover()
    {
        DiscoverCount++;
        return _catalog ??= new SensorCatalog(_hardware.ToList(), _sensors.Select(sensor => sensor.Info).ToList(), 1);
    }

    public bool Poll(IDictionary<string, double> values)
    {
        var seconds = (_clock() - Epoch).TotalSeconds;
        foreach (var sensor in _sensors)
        {
            var value = sensor.Value(seconds);
            if (double.IsFinite(value))
            {
                values[sensor.Info.Key] = value;
            }
        }

        return true;
    }

    public void Dispose()
    {
    }

    // ---- The desktop --------------------------------------------------------------------------------------------------------

    private void BuildDesktop()
    {
        const string cpu = "demo/cpu";
        Hardware(cpu, "AMD Ryzen 9 7950X", HardwareKind.Cpu);
        Sensor(cpu, "temperature/package", T("Kern (Tctl/Tdie)", "Core (Tctl/Tdie)"), SensorKind.Temperature, t => CpuTemperature(t) + Noise(t, 1) * 0.8, SensorRole.CpuTemperature);
        Sensor(cpu, "temperature/ccd1", "CCD1 (Tdie)", SensorKind.Temperature, t => CpuTemperature(t) - 3.2 + Noise(t, 2) * 1.1);
        Sensor(cpu, "temperature/ccd2", "CCD2 (Tdie)", SensorKind.Temperature, t => CpuTemperature(t) - 6.4 + Noise(t, 3) * 1.1);
        Sensor(cpu, "voltage/core", T("Kern (SVI3 TFN)", "Core (SVI3 TFN)"), SensorKind.Voltage, t => 1.02 + 0.26 * CpuWork(t) + Noise(t, 4) * 0.012);
        Sensor(cpu, "power/package", T("Paket", "Package"), SensorKind.Power, t => 38 + 182 * CpuWork(t) + Noise(t, 5) * 3, SensorRole.CpuPower);
        Sensor(cpu, "clock/average", T("Kerne (Durchschnitt)", "Cores (Average)"), SensorKind.Clock, t => Enumerable.Range(0, 16).Average(core => CoreClock(t, core)), SensorRole.CpuClock);
        for (var core = 0; core < 16; core++)
        {
            var index = core;
            Sensor(cpu, $"clock/core{index}", F("Kern {0}", "Core {0}", index + 1), SensorKind.Clock, t => CoreClock(t, index));
        }

        Sensor(cpu, "load/total", T("CPU gesamt", "CPU Total"), SensorKind.Load, t => Enumerable.Range(0, 16).Average(core => CoreLoad(t, core)), SensorRole.CpuLoad);
        for (var core = 0; core < 16; core++)
        {
            var index = core;
            Sensor(cpu, $"load/core{index}", F("Kern {0}", "Core {0}", index + 1), SensorKind.Load, t => CoreLoad(t, index));
        }

        const string gpu = "demo/gpu";
        Hardware(gpu, "NVIDIA GeForce RTX 4080", HardwareKind.Gpu);
        Sensor(gpu, "temperature/core", T("GPU-Kern", "GPU Core"), SensorKind.Temperature, t => GpuTemperature(t), SensorRole.GpuTemperature);
        Sensor(gpu, "temperature/hotspot", T("GPU-Hotspot", "GPU Hot Spot"), SensorKind.Temperature, t => GpuTemperature(t) + 8.5 + 5 * GpuWork(t) + Noise(t, 20) * 0.6);
        Sensor(gpu, "temperature/memory", T("GPU-Speicher", "GPU Memory"), SensorKind.Temperature, t => GpuTemperature(t) + 5.5 + Noise(t, 21) * 0.5);
        Sensor(gpu, "clock/core", T("GPU-Kern", "GPU Core"), SensorKind.Clock, t => GpuWork(t) < 0.08 ? 210 + Noise(t, 22) * 15 : 2205 + 600 * GpuWork(t) + Noise(t, 23) * 25);
        Sensor(gpu, "clock/memory", T("GPU-Speicher", "GPU Memory"), SensorKind.Clock, t => GpuWork(t) < 0.08 ? 405 : 11201);
        Sensor(gpu, "load/core", T("GPU-Kern", "GPU Core"), SensorKind.Load, t => Percent(GpuWork(t) * 100 + Noise(t, 24) * 3), SensorRole.GpuLoad);
        Sensor(gpu, "load/memory", T("GPU-Speicher belegt", "GPU Memory Used"), SensorKind.Load, t => GpuMemoryUsed(t) / 16376 * 100, SensorRole.GpuMemoryLoad);
        Sensor(gpu, "power/package", T("GPU-Paket", "GPU Package"), SensorKind.Power, t => 17 + 283 * GpuWork(t) + Noise(t, 25) * 4, SensorRole.GpuPower);
        Sensor(gpu, "fan/0", T("GPU-Lüfter", "GPU Fan"), SensorKind.Fan, t => GpuFan(t));
        Sensor(gpu, "control/0", T("GPU-Lüfter", "GPU Fan"), SensorKind.Control, t => GpuFan(t) / 3000 * 100);
        Sensor(gpu, "smalldata/used", T("GPU-Speicher belegt", "GPU Memory Used"), SensorKind.SmallData, t => GpuMemoryUsed(t));
        Sensor(gpu, "smalldata/total", T("GPU-Speicher gesamt", "GPU Memory Total"), SensorKind.SmallData, _ => 16376);

        const string board = "demo/mainboard";
        const string superIo = "demo/mainboard/superio";
        Hardware(board, "ASUS ROG STRIX X670E-E GAMING WIFI", HardwareKind.Motherboard);
        Hardware(superIo, "Nuvoton NCT6799D", HardwareKind.Controller, board);
        Sensor(superIo, "temperature/motherboard", T("Mainboard", "Motherboard"), SensorKind.Temperature, t => 32.5 + 6 * CpuWork(t) + Noise(t, 30) * 0.4, SensorRole.MotherboardTemperature);
        Sensor(superIo, "temperature/cpu", T("CPU (Sockel)", "CPU Socket"), SensorKind.Temperature, t => 39 + 28 * CpuWork(t) + Noise(t, 31) * 0.6);
        Sensor(superIo, "temperature/chipset", T("Chipsatz", "Chipset"), SensorKind.Temperature, t => 49 + 4 * GpuWork(t) + Noise(t, 32) * 0.4);
        Sensor(superIo, "temperature/vrm", "VRM", SensorKind.Temperature, t => 41 + 24 * CpuWork(t) + Noise(t, 33) * 0.5);
        Sensor(superIo, "voltage/vcore", "Vcore", SensorKind.Voltage, t => 1.06 + 0.24 * CpuWork(t) + Noise(t, 34) * 0.01);
        Sensor(superIo, "voltage/12v", "+12V", SensorKind.Voltage, t => 12.096 - 0.06 * GpuWork(t) + Noise(t, 35) * 0.012);
        Sensor(superIo, "voltage/5v", "+5V", SensorKind.Voltage, t => 5.04 + Noise(t, 36) * 0.01);
        Sensor(superIo, "voltage/3v3", T("+3,3V", "+3.3V"), SensorKind.Voltage, t => 3.328 + Noise(t, 37) * 0.008);
        Sensor(superIo, "fan/cpu", T("CPU-Lüfter", "CPU Fan"), SensorKind.Fan, t => CpuFan(t), SensorRole.FanSpeed);
        Sensor(superIo, "fan/chassis1", T("Gehäuselüfter 1", "Chassis Fan 1"), SensorKind.Fan, t => 690 + 320 * Math.Max(CpuWork(t), GpuWork(t)) + Noise(t, 38) * 8);
        Sensor(superIo, "fan/chassis2", T("Gehäuselüfter 2", "Chassis Fan 2"), SensorKind.Fan, t => 705 + 330 * Math.Max(CpuWork(t), GpuWork(t)) + Noise(t, 39) * 8);
        Sensor(superIo, "control/cpu", T("CPU-Lüfter", "CPU Fan"), SensorKind.Control, t => CpuFan(t) / 1900 * 100);

        const string memory = "demo/memory";
        Hardware(memory, T("Arbeitsspeicher", "Total Memory"), HardwareKind.Memory);
        Sensor(memory, "load/0", T("Speicher", "Memory"), SensorKind.Load, t => DesktopMemoryUsed(t) / 63.2 * 100, SensorRole.MemoryLoad);
        Sensor(memory, "data/used", T("Belegt", "Memory Used"), SensorKind.Data, t => DesktopMemoryUsed(t), SensorRole.MemoryUsed);
        Sensor(memory, "data/available", T("Verfügbar", "Memory Available"), SensorKind.Data, t => 63.2 - DesktopMemoryUsed(t));

        Drive("demo/nvme0", "Samsung SSD 990 PRO 2TB", 61.4, 40, seed: 50, withRoles: true);
        Drive("demo/nvme1", "WD_BLACK SN850X 1TB", 83.7, 36, seed: 60, withRoles: false);

        const string network = "demo/net0";
        Hardware(network, "Intel(R) Ethernet Controller I226-V", HardwareKind.Network);
        Sensor(network, "throughput/download", "Download", SensorKind.Throughput, t => Download(t, 70, 280e6), SensorRole.NetworkDownload);
        Sensor(network, "throughput/upload", "Upload", SensorKind.Throughput, t => Download(t, 71, 24e6) * 0.4, SensorRole.NetworkUpload);
        Sensor(network, "load/utilization", T("Auslastung", "Network Utilization"), SensorKind.Load, t => Percent(Download(t, 70, 280e6) / 312.5e6 * 100));
        Sensor(network, "data/downloaded", T("Empfangen", "Data Downloaded"), SensorKind.Data, t => 3.2 + DayFraction(t) * 41.6);
        Sensor(network, "data/uploaded", T("Gesendet", "Data Uploaded"), SensorKind.Data, t => 0.4 + DayFraction(t) * 5.9);
    }

    private void Drive(string key, string name, double usedPercent, double idleTemperature, int seed, bool withRoles)
    {
        // English: LHM's names on the desktop, the macOS source's on the MacBook
        var mac = Computer == DemoComputer.MacBook;
        Hardware(key, name, HardwareKind.Storage);
        Sensor(key, "temperature/0", T("Temperatur", "Temperature"), SensorKind.Temperature, t => idleTemperature + 9 * DriveActivity(t, seed) / 100 + Noise(t, seed, 8) * 0.8,
            withRoles ? SensorRole.DriveTemperature : SensorRole.None);
        Sensor(key, "load/used", T("Belegter Speicherplatz", "Used Space"), SensorKind.Load, t => usedPercent + DayFraction(t) * 0.3);
        Sensor(key, "load/activity", T("Aktivität", mac ? "Activity" : "Total Activity"), SensorKind.Load, t => DriveActivity(t, seed), withRoles ? SensorRole.DriveActivity : SensorRole.None);
        Sensor(key, "throughput/read", T("Lesen", mac ? "Read" : "Read Rate"), SensorKind.Throughput, t => DriveActivity(t, seed) / 100 * 2.4e9 * (0.6 + 0.4 * Noise(t, seed + 1)));
        Sensor(key, "throughput/write", T("Schreiben", mac ? "Write" : "Write Rate"), SensorKind.Throughput, t => DriveActivity(t, seed + 2) / 100 * 0.9e9 * (0.5 + 0.5 * Noise(t, seed + 3)));
    }

    // ---- The MacBook --------------------------------------------------------------------------------------------------------

    private void BuildMacBook()
    {
        const string system = "demo/system";
        Hardware(system, "MacBook Pro", HardwareKind.System);
        Sensor(system, "power/total", T("Gesamtleistung", "Total power"), SensorKind.Power, t => 6 + 22 * CpuWork(t) + 14 * GpuWork(t) + Noise(t, 80) * 0.6, SensorRole.SystemPower);
        Sensor(system, "fan/left", T("Lüfter links", "Left fan"), SensorKind.Fan, t => MacFan(t, 81), SensorRole.FanSpeed);
        Sensor(system, "fan/right", T("Lüfter rechts", "Right fan"), SensorKind.Fan, t => MacFan(t, 82));

        const string soc = "demo/soc";
        Hardware(soc, "Apple M3 Pro", HardwareKind.Cpu);
        Sensor(soc, "temperature/p-cluster", "P-Cluster", SensorKind.Temperature, t => 41 + 52 * CpuWork(t) + Noise(t, 83) * 1.2, SensorRole.CpuTemperature);
        Sensor(soc, "temperature/e-cluster", "E-Cluster", SensorKind.Temperature, t => 38 + 30 * CpuWork(t) + Noise(t, 84) * 0.9);
        Sensor(soc, "power/cpu", T("CPU-Leistung", "CPU power"), SensorKind.Power, t => 0.4 + 26 * Math.Pow(CpuWork(t), 1.4) + Noise(t, 85) * 0.3 + 0.3, SensorRole.CpuPower);
        Sensor(soc, "clock/p-cluster", "P-Cluster", SensorKind.Clock, t => CpuWork(t) < 0.1 ? 702 + Noise(t, 86) * 40 + 40 : 2400 + 1656 * CpuWork(t), SensorRole.CpuClock);
        Sensor(soc, "clock/e-cluster", "E-Cluster", SensorKind.Clock, t => 1020 + 1728 * Math.Min(1, CpuWork(t) * 1.6) + Noise(t, 87) * 30);
        Sensor(soc, "load/total", T("CPU gesamt", "CPU total"), SensorKind.Load, t => Percent(CpuWork(t) * 100 * 0.9 + Noise(t, 88) * 4 + 2), SensorRole.CpuLoad);
        Sensor(soc, "load/p-cores", T("P-Kerne", "P-cores"), SensorKind.Load, t => Percent(CpuWork(t) * 100 + Noise(t, 89) * 5));
        Sensor(soc, "load/e-cores", T("E-Kerne", "E-cores"), SensorKind.Load, t => Percent(18 + CpuWork(t) * 60 + Noise(t, 90) * 6));

        const string gpu = "demo/soc/gpu";
        Hardware(gpu, T("Apple M3 Pro GPU (18 Kerne)", "Apple M3 Pro GPU (18 cores)"), HardwareKind.Gpu);
        Sensor(gpu, "temperature/0", "GPU", SensorKind.Temperature, t => 39 + 40 * GpuWork(t) + Noise(t, 91) * 0.8, SensorRole.GpuTemperature);
        Sensor(gpu, "power/0", T("GPU-Leistung", "GPU power"), SensorKind.Power, t => 0.05 + 18 * GpuWork(t) + Noise(t, 92) * 0.2 + 0.2, SensorRole.GpuPower);
        Sensor(gpu, "load/0", "GPU", SensorKind.Load, t => Percent(GpuWork(t) * 100 + Noise(t, 93) * 2), SensorRole.GpuLoad);
        Sensor(gpu, "clock/0", "GPU", SensorKind.Clock, t => GpuWork(t) < 0.06 ? 338 : 600 + 780 * GpuWork(t));

        const string memory = "demo/memory";
        Hardware(memory, T("Arbeitsspeicher", "Memory"), HardwareKind.Memory);
        Sensor(memory, "load/0", T("Speicher", "Memory"), SensorKind.Load, t => MacMemoryUsed(t) / 18 * 100, SensorRole.MemoryLoad);
        Sensor(memory, "data/used", T("Belegt", "Used"), SensorKind.Data, t => MacMemoryUsed(t), SensorRole.MemoryUsed);
        Sensor(memory, "data/available", T("Verfügbar", "Available"), SensorKind.Data, t => 18 - MacMemoryUsed(t));

        Drive("demo/ssd", "APPLE SSD AP0512Z", 72.8, 34, seed: 100, withRoles: true);

        const string wifi = "demo/wifi";
        Hardware(wifi, T("WLAN (en0)", "Wi-Fi (en0)"), HardwareKind.Network);
        Sensor(wifi, "throughput/download", "Download", SensorKind.Throughput, t => Download(t, 110, 62e6), SensorRole.NetworkDownload);
        Sensor(wifi, "throughput/upload", "Upload", SensorKind.Throughput, t => Download(t, 111, 9e6) * 0.5, SensorRole.NetworkUpload);
        Sensor(wifi, "data/downloaded", T("Empfangen", "Received"), SensorKind.Data, t => 0.9 + DayFraction(t) * 11.4);
        Sensor(wifi, "data/uploaded", T("Gesendet", "Sent"), SensorKind.Data, t => 0.1 + DayFraction(t) * 1.6);

        const string battery = "demo/battery";
        Hardware(battery, T("Akku", "Battery"), HardwareKind.Battery);
        Sensor(battery, "level/charge", T("Ladung", "Charge"), SensorKind.Level, t => BatteryCharge(t), SensorRole.BatteryCharge);
        Sensor(battery, "power/discharge", T("Entladeleistung", "Discharge power"), SensorKind.Power, t => 6 + 22 * CpuWork(t) + 14 * GpuWork(t) + Noise(t, 112) * 0.5, SensorRole.BatteryPower);
        Sensor(battery, "voltage/0", T("Spannung", "Voltage"), SensorKind.Voltage, t => 11.1 + 1.9 * BatteryCharge(t) / 100 + Noise(t, 113) * 0.01);
        Sensor(battery, "temperature/0", T("Temperatur", "Temperature"), SensorKind.Temperature, t => 30 + 6 * CpuWork(t) + Noise(t, 114, 10) * 0.3);
        Sensor(battery, "level/wear", T("Verschleiß", "Wear"), SensorKind.Level, _ => 7.4);
        Sensor(battery, "factor/cycles", T("Ladezyklen", "Charge cycles"), SensorKind.Factor, _ => 212);
    }

    // ---- The simulation -----------------------------------------------------------------------------------------------------

    /// <summary>The work of the processor (0 … 1): a slow wave of busy and quiet minutes, shorter bursts in it, noise.</summary>
    private static double CpuWork(double t)
    {
        var session = 0.5 + 0.5 * Wave(t, 420, 0.1);
        var burst = 0.5 + 0.5 * Wave(t, 47, 0.35);
        return Math.Clamp(0.06 + 0.62 * session * session * (0.45 + 0.55 * burst) + 0.05 * Noise(t, 900), 0.02, 1);
    }

    /// <summary>The work of the graphics card (0 … 1): long sessions (a game, a render) with quiet time between them.</summary>
    private static double GpuWork(double t)
    {
        var session = Math.Max(0, Wave(t, 600, 0.55));
        return Math.Clamp(0.02 + 0.9 * Math.Pow(session, 1.5) + 0.04 * Noise(t, 901), 0.01, 1);
    }

    private static double CpuTemperature(double t) => 39 + 46 * CpuWork(t);

    private static double GpuTemperature(double t) => 33 + 39 * GpuWork(t) + Noise(t, 902, 6) * 0.6;

    /// <summary>The load of one core: the preferred cores carry more, every core has its own noise.</summary>
    private static double CoreLoad(double t, int core)
    {
        var preference = 0.18 - core * 0.022;
        return Percent((CpuWork(t) + preference + 0.22 * Noise(t, 200 + core, 1.5)) * 100);
    }

    private static double CoreClock(double t, int core)
    {
        var load = CoreLoad(t, core) / 100;
        return Math.Min(5750, 3000 + 2600 * Math.Sqrt(load) + Noise(t, 300 + core, 1) * 60 - (core > 7 ? 120 : 0));
    }

    private static double GpuMemoryUsed(double t) => 1780 + 8900 * GpuWork(t) + Noise(t, 903, 20) * 60;

    /// <summary>Zero-RPM: the fans of the card stand still below 52 °C.</summary>
    private static double GpuFan(double t)
    {
        var temperature = GpuTemperature(t);
        return temperature < 52 ? 0 : 880 + (temperature - 52) * 52;
    }

    private static double CpuFan(double t) => 640 + 1050 * Math.Pow(CpuWork(t), 1.3) + Noise(t, 904) * 10;

    private static double MacFan(double t, int seed) => CpuWork(t) < 0.45 && GpuWork(t) < 0.4 ? 0 : 1200 + 2600 * Math.Max(CpuWork(t), GpuWork(t)) + Noise(t, seed) * 15;

    private static double DesktopMemoryUsed(double t) => 18.6 + 7.5 * CpuWork(t) + 6 * GpuWork(t) + Noise(t, 905, 30) * 0.8;

    private static double MacMemoryUsed(double t) => 9.4 + 3.6 * CpuWork(t) + 1.5 * GpuWork(t) + Noise(t, 906, 30) * 0.4;

    /// <summary>Activity of a drive (%): mostly idle with short bursts.</summary>
    private static double DriveActivity(double t, int seed)
    {
        var burst = Math.Max(0, Noise(t, seed, 3) - 0.35) / 0.65;
        return Percent(0.4 + burst * burst * 92);
    }

    /// <summary>A download (B/s): a trickle with downloads now and then that reach <paramref name="peak"/>.</summary>
    private static double Download(double t, int seed, double peak)
    {
        var transfer = Math.Max(0, Wave(t, 260, seed * 0.013) - 0.55) / 0.45;
        return 160_000 + transfer * peak * (0.85 + 0.15 * Noise(t, seed)) + Math.Abs(Noise(t, seed + 1, 1)) * 90_000;
    }

    /// <summary>The battery: from 100 % down to 22 % in four hours, then charged again.</summary>
    private static double BatteryCharge(double t)
    {
        var cycle = t % 14_400 / 14_400;
        return 100 - cycle * 78;
    }

    /// <summary>How far the day is (0 … 1): the counters of the network grow over a day.</summary>
    private static double DayFraction(double t) => t % 86_400 / 86_400;

    private static double Wave(double t, double period, double phase) => Math.Sin(2 * Math.PI * (t / period + phase));

    private static double Percent(double value) => Math.Clamp(value, 0, 100);

    /// <summary>Smooth noise in −1 … 1: a value per <paramref name="step"/> seconds from a seeded hash, eased between them.</summary>
    private static double Noise(double t, int seed, double step = 2)
    {
        var position = t / step;
        var index = (long)Math.Floor(position);
        var fraction = position - index;
        var ease = fraction * fraction * (3 - 2 * fraction);
        var from = Hash(seed, index);
        return from + (Hash(seed, index + 1) - from) * ease;
    }

    /// <summary>SplitMix64 of the seed and the step, as −1 … 1.</summary>
    private static double Hash(int seed, long step)
    {
        unchecked
        {
            var x = (ulong)step * 0x9E3779B97F4A7C15UL + (ulong)(seed + 1) * 0xD1B54A32D192ED03UL;
            x ^= x >> 30;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27;
            x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (x >> 11) * (1.0 / (1UL << 53)) * 2 - 1;
        }
    }

    // ---- Building the catalog -----------------------------------------------------------------------------------------------

    private void Hardware(string key, string name, HardwareKind kind, string? parent = null) => _hardware.Add(new HardwareInfo(key, name, kind, parent));

    private void Sensor(string hardware, string path, string name, SensorKind kind, Func<double, double> value, SensorRole role = SensorRole.None)
    {
        var order = _sensors.Count(sensor => sensor.Info.HardwareKey == hardware);
        _sensors.Add(new DemoSensor(new SensorInfo($"{hardware}/{path}", hardware, name, kind, role, order), value));
    }

    private sealed record DemoSensor(SensorInfo Info, Func<double, double> Value);

    // ---- The summaries ------------------------------------------------------------------------------------------------------

    private static SystemSummary SummaryOf(DemoComputer computer) => computer == DemoComputer.MacBook ? MacBookSummary : DesktopSummary;

    private static SystemSummary DesktopSummary => new()
    {
        Os = new OsSummary("Windows 11 Pro", "24H2", "26100.2605", "x64", new DateTimeOffset(2025, 3, 14, 18, 2, 0, TimeSpan.FromHours(1)), TimeSpan.FromHours(51.4)),
        Computer = new ComputerSummary("ANNA-PC", "ROG STRIX X670E-E GAMING WIFI", "ASUS"),
        Cpu = new CpuSummary
        {
            Name = "AMD Ryzen 9 7950X 16-Core Processor", Vendor = "AMD", Cores = 16, Threads = 32, Packages = 1, BaseClockMhz = 4500, MaxClockMhz = 5700,
            L1CacheKb = 1024, L2CacheKb = 16384, L3CacheKb = 65536, Socket = "AM5", Features = ["SSE4.2", "AVX2", "AVX-512", "AES", "SHA", "SMT"],
        },
        Gpus = [new GpuSummary("NVIDIA GeForce RTX 4080", "NVIDIA", 16L * 1024 * 1024 * 1024, "566.36", new DateTimeOffset(2024, 12, 2, 0, 0, 0, TimeSpan.Zero))],
        Memory = new MemorySummary
        {
            TotalBytes = 64L * 1024 * 1024 * 1024,
            Type = "DDR5",
            Modules =
            [
                new MemoryModuleSummary("DIMM_A2", 32L * 1024 * 1024 * 1024, 6000, "DDR5", "G.Skill", "F5-6000J3038F16G")
                    { Bank = "P0 CHANNEL A", Ranks = 2, FormFactor = "DIMM", RatedSpeedMts = 6000, Voltage = 1.35, IsEcc = false },
                new MemoryModuleSummary("DIMM_B2", 32L * 1024 * 1024 * 1024, 6000, "DDR5", "G.Skill", "F5-6000J3038F16G")
                    { Bank = "P0 CHANNEL B", Ranks = 2, FormFactor = "DIMM", RatedSpeedMts = 6000, Voltage = 1.35, IsEcc = false },
            ],
            Slots = 4,
            MaxBytes = 192L * 1024 * 1024 * 1024,
        },
        Motherboard = new MotherboardSummary("ASUSTeK COMPUTER INC.", "ROG STRIX X670E-E GAMING WIFI", "American Megatrends Inc.", "2613",
            new DateTimeOffset(2024, 10, 18, 0, 0, 0, TimeSpan.Zero)),
        Drives =
        [
            new DriveSummary("Samsung SSD 990 PRO 2TB", 2_000_398_934_016, "NVMe", DriveKind.Nvme),
            new DriveSummary("WD_BLACK SN850X 1TB", 1_000_204_886_016, "NVMe", DriveKind.Nvme),
        ],
        Displays = [new DisplaySummary("DELL U2723QE", 3840, 2160, 60), new DisplaySummary("LG 27GP850-B", 2560, 1440, 165)],
        NetworkAdapters =
        [
            new NetworkAdapterSummary("Intel(R) Ethernet Controller I226-V", NetworkKind.Ethernet, 2_500_000_000),
            new NetworkAdapterSummary("MediaTek Wi-Fi 6E MT7922 (RZ616)", NetworkKind.WiFi),
        ],
    };

    private static SystemSummary MacBookSummary => new()
    {
        Os = new OsSummary("macOS Sequoia", "15.5", "24F74", "arm64", null, TimeSpan.FromHours(126.2)),
        Computer = new ComputerSummary("ANNAS-MACBOOK", T("MacBook Pro (14 Zoll, Nov. 2023)", "MacBook Pro (14-inch, Nov 2023)"), "Apple"),
        Cpu = new CpuSummary
        {
            Name = "Apple M3 Pro", Vendor = "Apple", Cores = 12, Threads = 12, PerformanceCores = 6, EfficiencyCores = 6, Packages = 1, MaxClockMhz = 4056,
            L1CacheKb = 192, L2CacheKb = 16384, Features = ["NEON", "AES", "SHA3", "SME"],
        },
        Gpus = [new GpuSummary(T("Apple M3 Pro (18 Kerne)", "Apple M3 Pro (18 cores)"), "Apple")],
        Memory = new MemorySummary { TotalBytes = 18L * 1024 * 1024 * 1024, Type = "LPDDR5" },
        Drives = [new DriveSummary("APPLE SSD AP0512Z", 500_277_792_768, "Apple Fabric", DriveKind.Nvme)],
        Displays = [new DisplaySummary("Liquid Retina XDR", 3024, 1964, 120)],
        NetworkAdapters = [new NetworkAdapterSummary(T("WLAN (en0)", "Wi-Fi (en0)"), NetworkKind.WiFi)],
        Battery = new BatterySummary(72_600, 67_200, 212, "Li-ion"),
    };
}
