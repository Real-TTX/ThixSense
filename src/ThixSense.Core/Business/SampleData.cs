using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;

namespace ThixSense.Core.Business;

/// <summary>
/// Sample data for the snapshots, the self test and the tests – always in the data folder of the run (never the person's): the demo computer as
/// this computer ("ANNA-PC") with favourites and sensors in the tray, three alerts, two finished logs (the values of the demo source, packed like
/// the cloud carries them) and the MacBook of the account ("ANNAS-MACBOOK") in the list of computers.
/// </summary>
public static class SampleData
{
    /// <summary>The id of the demo desktop (this computer in the pictures).</summary>
    public static readonly Guid DesktopId = ComputerService.IdFrom("demo:ANNA-PC");

    /// <summary>The id of the MacBook of the account.</summary>
    public static readonly Guid MacBookId = ComputerService.IdFrom("demo:ANNAS-MACBOOK");

    /// <summary>Creates the sample rows once per data folder (needs <see cref="ComputerService.ThisComputerId"/> = <see cref="DesktopId"/> for the pictures).</summary>
    public static void Create()
    {
        if (AlertService.List().Count > 0)
        {
            return;
        }

        foreach (var key in new[] { "demo/cpu/temperature/package", "demo/gpu/temperature/core", "demo/cpu/load/total", "demo/gpu/load/core", "demo/memory/load/0",
                     "demo/net0/throughput/download" })
        {
            SensorPreferenceService.SetFavorite(key, true);
        }

        SensorPreferenceService.Set("demo/cpu/temperature/package", SensorPreferenceService.Of("demo/cpu/temperature/package") with { ShowInTray = true, CustomName = "CPU" });
        SensorPreferenceService.Set("demo/gpu/temperature/core", SensorPreferenceService.Of("demo/gpu/temperature/core") with { ShowInTray = true, CustomName = "GPU" });

        AlertService.Create(new AlertInput
        {
            Name = "CPU zu heiß", Role = SensorRole.CpuTemperature, SensorName = "CPU-Temperatur", Comparison = AlertComparison.Above, Threshold = 90,
            DurationSeconds = 10, CooldownMinutes = 15, StartLog = true,
        });
        AlertService.Create(new AlertInput
        {
            Name = "Grafikkarte über 83 °C", SensorKey = "demo/gpu/temperature/hotspot", Role = SensorRole.None, SensorName = "GPU-Hotspot", Kind = SensorKind.Temperature,
            ComputerId = DesktopId, Comparison = AlertComparison.Above, Threshold = 83, DurationSeconds = 30, CooldownMinutes = 30,
        });
        AlertService.Create(new AlertInput
        {
            Name = "Akku fast leer", Role = SensorRole.BatteryCharge, SensorName = "Akkuladung", Comparison = AlertComparison.Below, Threshold = 15,
            DurationSeconds = 0, CooldownMinutes = 60, ComputerId = MacBookId,
        });

        var now = AppClock.Stamp();
        AddLog(DemoComputer.Desktop, DesktopId, "Spiele-Abend: Cyberpunk", "RTX 4080 mit Pfadverfolgung, 1440p", now.AddDays(-2).AddHours(-3), TimeSpan.FromMinutes(42), 2000,
            ["demo/cpu/temperature/package", "demo/cpu/power/package", "demo/gpu/temperature/core", "demo/gpu/temperature/hotspot", "demo/gpu/power/package", "demo/gpu/load/core"]);
        AddLog(DemoComputer.MacBook, MacBookId, "Export im Zug", "Video-Export in Final Cut, im Akkubetrieb", now.AddDays(-5), TimeSpan.FromMinutes(18), 1000,
            ["demo/soc/temperature/p-cluster", "demo/soc/power/cpu", "demo/soc/gpu/power/0", "demo/battery/level/charge"]);

        AddComputer(DemoComputer.MacBook, MacBookId, now.AddMinutes(-7), "1.0.0");
    }

    /// <summary>A finished log of the demo source: its samples packed into the record, as the cloud carries them.</summary>
    private static void AddLog(DemoComputer computer, Guid computerId, string name, string note, DateTimeOffset start, TimeSpan length, int intervalMs, IReadOnlyList<string> keys)
    {
        var moment = start;
        var source = new DemoSensorSource(computer, () => moment);
        var catalog = source.Discover();
        var sensors = keys.Select(key => catalog.Find(key)!).ToList();
        var stats = new SensorStats[sensors.Count];
        var samples = new List<(DateTimeOffset, IReadOnlyList<double?>)>();
        for (; moment <= start + length; moment = moment.AddMilliseconds(intervalMs))
        {
            var values = new Dictionary<string, double>();
            source.Poll(values);
            var row = sensors.Select(sensor => values.TryGetValue(sensor.Key, out var value) ? value : (double?)null).ToList();
            for (var index = 0; index < row.Count; index++)
            {
                if (row[index] is { } value)
                {
                    stats[index] = stats[index].Add(value);
                }
            }

            samples.Add((moment, row));
        }

        var logged = sensors.Select((sensor, index) => new LoggedSensor(sensor.Key, sensor.Name, catalog.FindHardware(sensor.HardwareKey)!.Name, sensor.Kind,
            Math.Round(stats[index].Minimum, 3), Math.Round(stats[index].Maximum, 3), Math.Round(stats[index].Average, 3))).ToList();
        var end = start + length;
        SenseStore.Save(new LogSession
        {
            CreateDate = start, UpdateDate = end, Name = name, Note = note, ComputerId = computerId, ComputerName = DemoSensorSource.NameOf(computer),
            Start = start, End = end, IntervalMs = intervalMs, SampleCount = samples.Count, Sensors = logged,
            Samples = LogService.Pack(LogService.BuildCsv(logged, samples, decimalComma: true)),
        }, SyncState.Synced);
        DataEvents.Raise(EntityKind.Log);
    }

    /// <summary>Another computer of the account with its status as it wrote it last.</summary>
    private static void AddComputer(DemoComputer computer, Guid id, DateTimeOffset lastSeen, string version)
    {
        var moment = lastSeen;
        var source = new DemoSensorSource(computer, () => moment);
        var catalog = source.Discover();
        var values = new Dictionary<string, double>();
        source.Poll(values);
        var summary = source.Summary;
        SenseStore.Save(new ComputerEntry
        {
            Id = id, CreateDate = lastSeen.AddDays(-30), UpdateDate = lastSeen, Name = source.ComputerName,
            Os = $"{summary.Os?.Name} {summary.Os?.Version}", Model = summary.Computer?.Model ?? "", Cpu = summary.Cpu?.Name ?? "",
            Gpu = summary.Gpus.FirstOrDefault()?.Name ?? "", MemoryGb = Math.Round((summary.Memory?.TotalBytes ?? 0) / 1024d / 1024 / 1024, 1), Summary = summary,
            Values = catalog.Sensors.Where(sensor => sensor.Role != SensorRole.None && values.ContainsKey(sensor.Key))
                .ToDictionary(sensor => sensor.Role, sensor => new SensorValue(Math.Round(values[sensor.Key], 3), sensor.Kind)),
            LastSeen = lastSeen, AppVersion = version,
        }, SyncState.Synced);
        DataEvents.Raise(EntityKind.Computer, id);
    }
}
