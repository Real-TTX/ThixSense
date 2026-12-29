using System.Diagnostics;
using System.Globalization;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Linux;

/// <summary>
/// The sensors of Linux, read from the files of the kernel (no rights needed): the chips of /sys/class/hwmon (temperatures, fans, voltages, currents, power, clocks), the load and clock of the processor,
/// memory, disks, network adapters, the battery and AMD cards; a card of NVIDIA is asked by its own nvidia-smi. Keys: hwmon/&lt;chip&gt;/&lt;file&gt;, cpu/…, memory/…, disk/&lt;name&gt;/…, net/&lt;name&gt;/…,
/// battery/…, gpu/… Tests give a folder that stands for "/".
/// </summary>
public sealed class LinuxSensors(string root = "/") : ISensorSource
{
    private readonly Dictionary<string, (string File, double Factor)> _files = [];
    private readonly Dictionary<string, (double Amount, long At)> _counters = [];
    private readonly HashSet<SensorRole> _roles = [];
    private readonly List<HardwareInfo> _hardware = [];
    private readonly List<SensorInfo> _sensors = [];
    private (long Idle, long Total)[] _ticks = [];
    private NvidiaReader? _nvidia;
    private string _devices = "";
    private long _version;

    public SourceStatus Status => new("Linux", _files.Keys.Any(key => key.StartsWith("hwmon/", StringComparison.Ordinal)) ? SourceState.Full : SourceState.Limited, T("Die Werte kommen vom Kernel.", "The values come from the kernel."),
        T("Fehlen Lüfter oder Spannungen des Mainboards, findet „sensors-detect“ (Paket lm-sensors) das passende Kernel-Modul.", "If fans or voltages of the mainboard are missing, “sensors-detect” (package lm-sensors) finds the kernel module for them."));

    public SensorCatalog Discover()
    {
        _files.Clear();
        _roles.Clear();
        _hardware.Clear();
        _sensors.Clear();
        _devices = Devices();
        Processor();
        Memory();
        Chips();
        Cards();
        Disks();
        Adapters();
        Battery();
        return new SensorCatalog([.. _hardware], [.. _sensors], ++_version);
    }

    public bool Poll(IDictionary<string, double> values)
    {
        if (Devices() != _devices)
        {
            return false;
        }

        foreach (var (key, (file, factor)) in _files)
        {
            if (Number(file) is { } value)
            {
                values[key] = value * factor;
            }
        }

        PollProcessor(values);
        PollMemory(values);
        PollDisks(values);
        foreach (var sensor in _sensors.Where(sensor => sensor.Key.StartsWith("net/", StringComparison.Ordinal)))
        {
            var parts = sensor.Key.Split('/');
            Rate(values, sensor.Key, Number(At("sys/class/net", parts[1], "statistics", parts[2] == "down" ? "rx_bytes" : "tx_bytes")));
        }

        _nvidia?.Fill(values);
        return true;
    }

    public void Dispose() => _nvidia?.Dispose();

    // ---- What there is ------------------------------------------------------------------------------------------------

    private void Processor()
    {
        var name = Lines("proc/cpuinfo").FirstOrDefault(line => line.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim();
        _hardware.Add(new HardwareInfo("cpu", name ?? T("Prozessor", "Processor"), HardwareKind.Cpu));
        Add("cpu/load", "cpu", T("Auslastung", "Load"), SensorKind.Load, SensorRole.CpuLoad);
        _ticks = Ticks();
        for (var core = 0; core < _ticks.Length - 1; core++)
        {
            Add($"cpu/load/{core}", "cpu", F("Auslastung Kern {0}", "Load core {0}", core), SensorKind.Load);
        }

        if (Number(At("sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq")) is not null)
        {
            Add("cpu/clock", "cpu", T("Takt (Mittel)", "Clock (average)"), SensorKind.Clock, SensorRole.CpuClock);
        }

        // only the administrator may read it since 2020: then it is left out
        if (Number(At("sys/class/powercap/intel-rapl:0/energy_uj")) is not null)
        {
            Add("cpu/power", "cpu", T("Leistung", "Power"), SensorKind.Power, SensorRole.CpuPower);
        }
    }

    private void Memory()
    {
        _hardware.Add(new HardwareInfo("memory", T("Arbeitsspeicher", "Memory"), HardwareKind.Memory));
        Add("memory/load", "memory", T("Belegt", "In use"), SensorKind.Load, SensorRole.MemoryLoad);
        Add("memory/used", "memory", T("Belegt", "In use"), SensorKind.Data, SensorRole.MemoryUsed);
        Add("memory/free", "memory", T("Verfügbar", "Available"), SensorKind.Data);
        Add("memory/swap", "memory", T("Auslagerung", "Swap"), SensorKind.Data);
    }

    private void Chips()
    {
        var seen = new Dictionary<string, int>();
        foreach (var chip in Folders("sys/class/hwmon"))
        {
            var name = Text(Path.Combine(chip, "name"));
            var (kind, title) = name switch
            {
                "coretemp" or "k10temp" or "zenpower" or "cpu_thermal" => (HardwareKind.Cpu, ""),
                "amdgpu" or "radeon" or "nouveau" or "i915" or "xe" => (HardwareKind.Gpu, F("Grafik ({0})", "Graphics ({0})", name)),
                "nvme" or "drivetemp" => (HardwareKind.Storage, Text(Path.Combine(chip, "device", "model")) is { Length: > 0 } model ? model : name),
                "acpitz" => (HardwareKind.System, "ACPI"),
                _ when name.StartsWith("BAT", StringComparison.Ordinal) => (HardwareKind.Battery, name),
                _ when name.StartsWith("iwlwifi", StringComparison.Ordinal) || name.Contains("phy", StringComparison.Ordinal) => (HardwareKind.Network, name),
                _ => (HardwareKind.Motherboard, name),
            };
            var key = seen.TryAdd(name, 0) ? name : $"{name}-{++seen[name]}";
            var hardware = kind == HardwareKind.Cpu ? "cpu" : $"hwmon/{key}";
            var before = _sensors.Count;
            foreach (var file in Files(chip).Order(StringComparer.Ordinal))
            {
                var input = Path.GetFileName(file);
                var (kindOf, factor, role) = input switch
                {
                    _ when IsOne(input, "temp", "_input") => (SensorKind.Temperature, 0.001, kind switch
                    {
                        HardwareKind.Cpu => SensorRole.CpuTemperature,
                        HardwareKind.Gpu => SensorRole.GpuTemperature,
                        HardwareKind.Storage => SensorRole.DriveTemperature,
                        HardwareKind.Motherboard => SensorRole.MotherboardTemperature,
                        _ => SensorRole.None,
                    }),
                    _ when IsOne(input, "fan", "_input") => (SensorKind.Fan, 1, SensorRole.FanSpeed),
                    _ when IsOne(input, "in", "_input") => (SensorKind.Voltage, 0.001, SensorRole.None),
                    _ when IsOne(input, "curr", "_input") => (SensorKind.Current, 0.001, SensorRole.None),
                    _ when IsOne(input, "power", "_average") || IsOne(input, "power", "_input") => (SensorKind.Power, 0.000001, kind == HardwareKind.Gpu ? SensorRole.GpuPower : SensorRole.None),
                    _ when IsOne(input, "freq", "_input") => (SensorKind.Clock, 0.000001, SensorRole.None),
                    _ when IsOne(input, "pwm", "") => (SensorKind.Control, 100.0 / 255, SensorRole.None),
                    _ => (SensorKind.Noise, 0, SensorRole.None),
                };
                if (factor == 0 || Number(file) is not { } now || (kindOf == SensorKind.Temperature && now <= -200_000))
                {
                    continue; // limits and alarms, a socket nothing is connected to, or a drive that says 0 Kelvin because it does not measure
                }

                var stem = input.Split('_')[0];
                var label = Text(Path.Combine(chip, stem + "_label"));
                var sensor = $"hwmon/{key}/{input}";
                Add(sensor, hardware, label.Length > 0 ? label : Title(kindOf, stem), kindOf, role);
                _files[sensor] = (file, factor);
            }

            if (kind != HardwareKind.Cpu && _sensors.Count > before)
            {
                _hardware.Add(new HardwareInfo(hardware, title, kind));
            }
        }
    }

    private void Cards()
    {
        foreach (var card in Folders("sys/class/drm").Where(card => Path.GetFileName(card) is ['c', 'a', 'r', 'd', >= '0' and <= '9']))
        {
            var device = Path.Combine(card, "device");
            var key = $"gpu/{Path.GetFileName(card)}";
            if (Number(Path.Combine(device, "gpu_busy_percent")) is null)
            {
                continue; // only AMD tells here
            }

            _hardware.Add(new HardwareInfo(key, "AMD Radeon", HardwareKind.Gpu));
            Add(key + "/load", key, T("Auslastung", "Load"), SensorKind.Load, SensorRole.GpuLoad);
            _files[key + "/load"] = (Path.Combine(device, "gpu_busy_percent"), 1);
            if (Number(Path.Combine(device, "mem_info_vram_total")) is { } total and > 0)
            {
                Add(key + "/memory", key, T("Grafikspeicher belegt", "Graphics memory in use"), SensorKind.Load, SensorRole.GpuMemoryLoad);
                _files[key + "/memory"] = (Path.Combine(device, "mem_info_vram_used"), 100 / total);
            }
        }

        if (root == "/")
        {
            _nvidia ??= NvidiaReader.Start();
            foreach (var (key, name) in _nvidia?.Cards ?? [])
            {
                _hardware.Add(new HardwareInfo(key, name, HardwareKind.Gpu));
                Add(key + "/load", key, T("Auslastung", "Load"), SensorKind.Load, SensorRole.GpuLoad);
                Add(key + "/temperature", key, T("Temperatur", "Temperature"), SensorKind.Temperature, SensorRole.GpuTemperature);
                Add(key + "/power", key, T("Leistung", "Power"), SensorKind.Power, SensorRole.GpuPower);
                Add(key + "/clock", key, T("Takt", "Clock"), SensorKind.Clock);
                Add(key + "/memory", key, T("Grafikspeicher belegt", "Graphics memory in use"), SensorKind.Load, SensorRole.GpuMemoryLoad);
                Add(key + "/fan", key, T("Lüfter", "Fan"), SensorKind.Control);
            }
        }
    }

    private void Disks()
    {
        foreach (var disk in Folders("sys/block").Where(disk => Directory.Exists(Path.Combine(disk, "device")) && Number(Path.Combine(disk, "size")) > 0))
        {
            var (name, model) = (Path.GetFileName(disk), Text(Path.Combine(disk, "device", "model")));
            var key = $"disk/{name}";
            _hardware.Add(new HardwareInfo(key, model.Length > 0 ? model : name, HardwareKind.Storage));
            Add(key + "/activity", key, T("Aktivität", "Activity"), SensorKind.Load, SensorRole.DriveActivity);
            Add(key + "/read", key, T("Lesen", "Read"), SensorKind.Throughput);
            Add(key + "/write", key, T("Schreiben", "Write"), SensorKind.Throughput);
        }
    }

    private void Adapters()
    {
        // "device": a real adapter; bridges and containers have none. The one with the most traffic counts for the overview.
        foreach (var adapter in Folders("sys/class/net").Where(adapter => Directory.Exists(Path.Combine(adapter, "device"))).OrderByDescending(adapter => Number(Path.Combine(adapter, "statistics", "rx_bytes")) ?? 0))
        {
            var name = Path.GetFileName(adapter);
            var key = $"net/{name}";
            _hardware.Add(new HardwareInfo(key, name, HardwareKind.Network));
            Add(key + "/down", key, "Download", SensorKind.Throughput, SensorRole.NetworkDownload);
            Add(key + "/up", key, "Upload", SensorKind.Throughput, SensorRole.NetworkUpload);
        }
    }

    private void Battery()
    {
        foreach (var battery in Folders("sys/class/power_supply").Where(supply => Text(Path.Combine(supply, "type")) == "Battery" && Text(Path.Combine(supply, "scope")) != "Device"))
        {
            var key = $"battery/{Path.GetFileName(battery)}";
            _hardware.Add(new HardwareInfo(key, T("Akku", "Battery"), HardwareKind.Battery));
            foreach (var (file, title, kind, factor, role) in new[]
                     {
                         ("capacity", T("Ladestand", "Charge"), SensorKind.Level, 1, SensorRole.BatteryCharge), ("power_now", T("Leistung", "Power"), SensorKind.Power, 0.000001, SensorRole.BatteryPower),
                         ("voltage_now", T("Spannung", "Voltage"), SensorKind.Voltage, 0.000001, SensorRole.None), ("energy_now", T("Restkapazität", "Remaining capacity"), SensorKind.Energy, 0.001, SensorRole.None),
                     })
            {
                if (Number(Path.Combine(battery, file)) is not null)
                {
                    Add($"{key}/{file}", key, title, kind, role);
                    _files[$"{key}/{file}"] = (Path.Combine(battery, file), factor);
                }
            }
        }
    }

    // ---- What changes ---------------------------------------------------------------------------------------------------

    private void PollProcessor(IDictionary<string, double> values)
    {
        var ticks = Ticks();
        for (var index = 0; index < Math.Min(ticks.Length, _ticks.Length); index++)
        {
            var total = ticks[index].Total - _ticks[index].Total;
            if (total > 0)
            {
                values[index == 0 ? "cpu/load" : $"cpu/load/{index - 1}"] = Math.Clamp(100.0 * (total - (ticks[index].Idle - _ticks[index].Idle)) / total, 0, 100);
            }
        }

        _ticks = ticks;
        var clocks = Enumerable.Range(0, Math.Max(0, ticks.Length - 1)).Select(core => Number(At($"sys/devices/system/cpu/cpu{core}/cpufreq/scaling_cur_freq"))).OfType<double>().ToList();
        if (clocks.Count > 0)
        {
            values["cpu/clock"] = clocks.Average() / 1000;
        }

        if (_sensors.Any(sensor => sensor.Key == "cpu/power"))
        {
            Rate(values, "cpu/power", Number(At("sys/class/powercap/intel-rapl:0/energy_uj")) / 1_000_000);
        }
    }

    private void PollMemory(IDictionary<string, double> values)
    {
        const double perGigabyte = 1024 * 1024;
        var memory = Lines("proc/meminfo").Select(line => line.Split([':', ' '], StringSplitOptions.RemoveEmptyEntries)).Where(parts => parts.Length > 1).ToDictionary(parts => parts[0], parts => double.Parse(parts[1], CultureInfo.InvariantCulture));
        if (memory.TryGetValue("MemTotal", out var total) && memory.TryGetValue("MemAvailable", out var free) && total > 0)
        {
            values["memory/load"] = 100 * (total - free) / total;
            values["memory/used"] = (total - free) / perGigabyte;
            values["memory/free"] = free / perGigabyte;
            values["memory/swap"] = (memory.GetValueOrDefault("SwapTotal") - memory.GetValueOrDefault("SwapFree")) / perGigabyte;
        }
    }

    private void PollDisks(IDictionary<string, double> values)
    {
        foreach (var parts in Lines("proc/diskstats").Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(parts => parts.Length > 12 && _hardware.Any(hardware => hardware.Key == $"disk/{parts[2]}")))
        {
            // sectors of 512 bytes, whatever the disk has; the time it was busy in milliseconds
            var key = $"disk/{parts[2]}";
            Rate(values, key + "/read", double.Parse(parts[5], CultureInfo.InvariantCulture) * 512);
            Rate(values, key + "/write", double.Parse(parts[9], CultureInfo.InvariantCulture) * 512);
            Rate(values, key + "/activity", double.Parse(parts[12], CultureInfo.InvariantCulture) / 10, 100);
        }
    }

    /// <summary>What a counter grew by in a second.</summary>
    private void Rate(IDictionary<string, double> values, string key, double? amount, double most = double.MaxValue)
    {
        if (amount is not { } now)
        {
            return;
        }

        var at = Stopwatch.GetTimestamp();
        if (_counters.TryGetValue(key, out var last) && now >= last.Amount && Stopwatch.GetElapsedTime(last.At, at).TotalSeconds is var seconds and > 0.05)
        {
            values[key] = Math.Min(most, (now - last.Amount) / seconds);
        }

        _counters[key] = (now, at);
    }

    /// <summary>The processor and every core: user, nice, system, idle, iowait, irq, softirq, steal.</summary>
    private (long Idle, long Total)[] Ticks() => [.. Lines("proc/stat").TakeWhile(line => line.StartsWith("cpu", StringComparison.Ordinal)).Select(line =>
    {
        var ticks = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(text => long.Parse(text, CultureInfo.InvariantCulture)).ToArray();
        return (ticks[3] + ticks[4], ticks.Sum());
    })];

    // ---- Files ----------------------------------------------------------------------------------------------------------

    private void Add(string key, string hardware, string name, SensorKind kind, SensorRole role = SensorRole.None) =>
        _sensors.Add(new SensorInfo(key, hardware, name, kind, role != SensorRole.None && _roles.Add(role) ? role : SensorRole.None, _sensors.Count));

    private string Devices() => string.Join('|', new[] { "sys/block", "sys/class/net", "sys/class/power_supply", "sys/class/hwmon" }.SelectMany(Folders).Where(folder => !folder.Contains("/loop", StringComparison.Ordinal) && !folder.Contains("/veth", StringComparison.Ordinal)));

    private static bool IsOne(string name, string start, string end) =>
        name.StartsWith(start, StringComparison.Ordinal) && name.EndsWith(end, StringComparison.Ordinal) && name.Length > start.Length + end.Length && name[start.Length..^end.Length].All(char.IsAsciiDigit);

    private static string Title(SensorKind kind, string stem)
    {
        var number = new string([.. stem.Where(char.IsAsciiDigit)]);
        return kind switch
        {
            SensorKind.Temperature => F("Temperatur {0}", "Temperature {0}", number),
            SensorKind.Fan => F("Lüfter {0}", "Fan {0}", number),
            SensorKind.Voltage => F("Spannung {0}", "Voltage {0}", number),
            SensorKind.Current => F("Strom {0}", "Current {0}", number),
            SensorKind.Power => F("Leistung {0}", "Power {0}", number),
            SensorKind.Control => F("Lüftersteuerung {0}", "Fan control {0}", number),
            _ => F("Takt {0}", "Clock {0}", number),
        };
    }

    private string At(params string[] parts) => Path.Combine([root, .. parts]);

    private string[] Lines(string file)
    {
        try
        {
            return File.ReadAllLines(At(file));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private IEnumerable<string> Folders(string folder)
    {
        try
        {
            return Directory.Exists(At(folder)) ? Directory.GetFileSystemEntries(At(folder)).Order(StringComparer.Ordinal) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string[] Files(string folder)
    {
        try
        {
            return Directory.GetFiles(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string Text(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ""; // a sensor that sleeps, or one only the administrator may read
        }
    }

    private static double? Number(string file) => double.TryParse(Text(file), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
