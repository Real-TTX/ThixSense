using System.Text;
using System.Text.Json;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Tests;

/// <summary>
/// The business layer: the store with every entity (create, read, change, delete, tombstones, the JSON the cloud gets), alerts, logs (CSV,
/// statistics, the samples for the cloud, reading back, export), the computers, the sensor preferences, the settings and the permission checks.
/// </summary>
public sealed class CoreTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    // ---- The store ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void Every_entity_goes_into_its_table_and_comes_back_as_it_was()
    {
        var now = AppClock.Stamp();
        var alert = new AlertRule { CreateDate = now, UpdateDate = now, Name = "Heiß", Role = SensorRole.CpuTemperature, Kind = SensorKind.Temperature, Threshold = 90.5 };
        var log = new LogSession
        {
            CreateDate = now, UpdateDate = now, Name = "Test", ComputerId = TestData.ComputerId, ComputerName = "ANNA-PC", Start = now, End = now.AddMinutes(5),
            IntervalMs = 1000, SampleCount = 300, Sensors = [new LoggedSensor("k", "CPU", "AMD", SensorKind.Temperature, 40, 80, 61.5)], FileName = @"C:\nur\hier.csv",
            Samples = "H4sI",
        };
        var computer = new ComputerEntry
        {
            Id = SampleData.MacBookId, CreateDate = now, UpdateDate = now, Name = "ANNAS-MACBOOK", Os = "macOS 15.5", MemoryGb = 18,
            Summary = new Core.Sensors.DemoSensorSource(Core.Sensors.DemoComputer.MacBook).Summary,
            Values = new Dictionary<SensorRole, SensorValue> { [SensorRole.BatteryCharge] = new(78, SensorKind.Level), [SensorRole.CpuTemperature] = new(double.NaN, SensorKind.Temperature) },
            LastSeen = now, AppVersion = "1.0.0",
        };
        var preferences = new SensorPreferences
        {
            Id = TestData.ComputerId, CreateDate = now, UpdateDate = now,
            Sensors = new Dictionary<string, SensorPreference> { ["k"] = new() { CustomName = "CPU", IsFavorite = true, ShowInTray = true } },
            Compact = new CompactOptions { Columns = 2, ShowMinMax = true },
        };
        SenseStore.Save(alert);
        SenseStore.Save(log);
        SenseStore.Save(computer);
        SenseStore.Save(preferences);
        SenseStore.Close();

        Assert.Equal(alert, SenseStore.Find<AlertRule>(alert.Id)! with { SyncState = alert.SyncState });
        var readLog = SenseStore.Find<LogSession>(log.Id)!;
        Assert.Equal("", readLog.FileName); // a path of this computer is never part of the record
        Assert.Equal(log.Sensors, readLog.Sensors);
        Assert.Equal((log.Start, log.End, log.SampleCount, log.Samples), (readLog.Start, readLog.End, readLog.SampleCount, readLog.Samples));
        var readComputer = SenseStore.Find<ComputerEntry>(computer.Id)!;
        Assert.Equal(78, readComputer.Values[SensorRole.BatteryCharge].Value);
        Assert.True(double.IsNaN(readComputer.Values[SensorRole.CpuTemperature].Value));
        Assert.Equal(212, readComputer.Summary.Battery!.Cycles);
        Assert.Equal("Apple M3 Pro", readComputer.Summary.Cpu!.Name);
        var readPreferences = SenseStore.Find<SensorPreferences>(TestData.ComputerId)!;
        Assert.Equal("CPU", readPreferences.Sensors["k"].CustomName);
        Assert.Equal(2, readPreferences.Compact.Columns);
        Assert.Equal(SyncState.Pending, readPreferences.SyncState);

        // the JSON the cloud gets: camelCase, enums as words, nothing local
        var json = SenseStore.ReadData(EntityKind.Log, log.Id)!;
        Assert.Contains("\"computerName\":\"ANNA-PC\"", json);
        Assert.Contains("\"kind\":\"Temperature\"", json);
        Assert.DoesNotContain("hier.csv", json);
        Assert.DoesNotContain("syncState", json);

        // a delete leaves a tombstone until the cloud has it
        SenseStore.Delete(EntityKind.Alert, alert.Id, AppClock.Stamp(), keepTombstone: true);
        Assert.Null(SenseStore.Find<AlertRule>(alert.Id));
        Assert.True(SenseStore.StateOf(EntityKind.Alert, alert.Id)!.Value.IsDeleted);
        Assert.Contains(SenseStore.Pending(100), row => row.Kind == EntityKind.Alert && row.Id == alert.Id && row.IsDeleted);
    }

    [Fact]
    public void The_tables_follow_the_relational_rules()
    {
        Assert.Equal(["AlertRule", "LogSession", "ComputerEntry", "SensorPreferences"], EntityKinds.All.Select(EntityKinds.Table));
        Assert.Equal(["alerts", "logs", "computers", "preferences"], EntityKinds.All.Select(EntityKinds.Collection));
        Assert.All(EntityKinds.All, kind => Assert.True(EntityKinds.IsSynced(kind)));
        Assert.Equal(EntityKind.Computer, EntityKinds.FromCollection("computers"));
        Assert.Null(EntityKinds.FromCollection("profiles"));

        AlertService.Create(new AlertInput { Name = "x", Role = SensorRole.CpuLoad, Threshold = 90 });
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={AppPaths.DatabaseFile};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info('AlertRule')";
        using var reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
        {
            columns.Add(reader.GetString(0));
        }

        Assert.Equal(["Id", "SyncId", "Name", "Data", "ClientUpdateDate", "SyncState", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId", "UpdateState"], columns);
        Assert.Equal("sense.db", Path.GetFileName(AppPaths.DatabaseFile));
    }

    // ---- Alerts -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Alerts_are_created_changed_and_deleted_and_their_errors_show_at_their_field()
    {
        var rule = AlertService.Create(new AlertInput
        {
            Name = "  GPU heiß ", SensorKey = "demo/gpu/temperature/hotspot", SensorName = "GPU-Hotspot", Kind = SensorKind.Temperature, Threshold = 83,
            DurationSeconds = 30, CooldownMinutes = 30, ComputerId = TestData.ComputerId,
        });
        Assert.Equal("GPU heiß", rule.Name);
        Assert.Equal(rule, AlertService.Get(rule.Id)! with { SyncState = rule.SyncState });
        Assert.Equal("GPU-Hotspot über 83 °C für 30 s", AlertService.Describe(rule));
        Assert.True(AlertService.AppliesHere(rule));

        var changed = AlertService.Update(rule.Id, AlertService.ToInput(rule) with { Comparison = AlertComparison.Below, Threshold = 20 });
        Assert.Equal(AlertComparison.Below, changed.Comparison);
        Assert.Equal(rule.CreateDate, changed.CreateDate);
        Assert.Single(AlertService.List());

        // a rule by role takes the kind of the role
        var byRole = AlertService.Create(new AlertInput { Name = "Akku", Role = SensorRole.BatteryCharge, Comparison = AlertComparison.Below, Threshold = 15 });
        Assert.Equal(SensorKind.Level, byRole.Kind);
        Assert.Null(byRole.ComputerId);
        Assert.Equal(["Akku", "GPU heiß"], AlertService.List().Select(alert => alert.Name));

        // a sensor key means a sensor of one computer: a rule by key without a computer is for this one (never for every computer with that chip)
        var byKey = AlertService.Create(new AlertInput { Name = "SSD", SensorKey = "/nvme/0/temperature/0", Kind = SensorKind.Temperature, Threshold = 70 });
        Assert.Equal(TestData.ComputerId, byKey.ComputerId);
        AlertService.Delete(byKey.Id);

        Assert.Equal("Name", Assert.Throws<BusinessException>(() => AlertService.Create(new AlertInput { Role = SensorRole.CpuLoad })).Field);
        Assert.Equal("SensorKey", Assert.Throws<BusinessException>(() => AlertService.Create(new AlertInput { Name = "x" })).Field);
        Assert.Equal("Threshold", Assert.Throws<BusinessException>(() => AlertService.Create(new AlertInput { Name = "x", Role = SensorRole.CpuLoad, Threshold = 140 })).Field);
        Assert.Equal("Threshold", Assert.Throws<BusinessException>(() => AlertService.Create(new AlertInput { Name = "x", Role = SensorRole.CpuTemperature, Threshold = double.NaN })).Field);
        Assert.Equal("DurationSeconds", Assert.Throws<BusinessException>(() => AlertService.Create(new AlertInput { Name = "x", Role = SensorRole.CpuLoad, DurationSeconds = -1 })).Field);
        Assert.Equal("CooldownMinutes", Assert.Throws<BusinessException>(() => AlertService.Create(new AlertInput { Name = "x", Role = SensorRole.CpuLoad, CooldownMinutes = 5000 })).Field);

        AlertService.Delete(rule.Id);
        Assert.Null(AlertService.Get(rule.Id));
        Assert.True(SenseStore.StateOf(EntityKind.Alert, rule.Id)!.Value.IsDeleted);
        Assert.Throws<BusinessException>(() => AlertService.Delete(rule.Id));
        Assert.Throws<BusinessException>(() => AlertService.Update(rule.Id, AlertService.ToInput(rule)));
    }

    // ---- Logs ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_log_writes_its_csv_and_gets_its_statistics_and_samples_when_it_stops()
    {
        _data.UseDemo(ticks: 1, start: Start);
        var keys = new[] { "demo/cpu/temperature/package", "demo/gpu/power/package", "demo/net0/throughput/download" };
        var started = LogService.Start(new LogOptions { Name = "Benchmark", SensorKeys = keys, IntervalMs = 1000, DecimalComma = true });
        Assert.True(LogService.IsRunning);
        Assert.Equal("Benchmark", LogService.Current!.Name);
        Assert.Throws<BusinessException>(() => LogService.Start());
        Assert.StartsWith(SettingsService.SensorLogFolder(), started.FileName);

        var temperatures = new List<double>();
        for (var second = 1; second <= 10; second++)
        {
            AppClock.Pin(Start.AddSeconds(second));
            temperatures.Add(SensorHub.PollOnceForTests().ValueOf(keys[0])!.Value);
        }

        Assert.Equal(10, LogService.Current!.SampleCount);
        var stopped = LogService.Stop()!;
        Assert.False(LogService.IsRunning);
        Assert.Null(LogService.Stop());
        Assert.Equal(10, stopped.SampleCount);
        Assert.Equal(Start.AddSeconds(10), stopped.End);
        var cpu = stopped.Sensors[0];
        Assert.Equal(("Kern (Tctl/Tdie)", "AMD Ryzen 9 7950X", SensorKind.Temperature), (cpu.Name, cpu.Hardware, cpu.Kind));
        Assert.Equal(Math.Round(temperatures.Min(), 3), cpu.Minimum, 3);
        Assert.Equal(Math.Round(temperatures.Max(), 3), cpu.Maximum, 3);
        Assert.Equal(Math.Round(temperatures.Average(), 3), cpu.Average, 3);
        Assert.NotNull(stopped.Samples);

        // the file: UTF-8 with BOM, ";" between the columns, the decimal comma, the header with hardware, sensor and unit, the UTC time last
        var bytes = File.ReadAllBytes(stopped.FileName);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Zeit;AMD Ryzen 9 7950X – Kern (Tctl/Tdie) [°C];NVIDIA GeForce RTX 4080 – GPU-Paket [W];Intel(R) Ethernet Controller I226-V – Download [B/s];Zeit (UTC)", lines[0]);
        Assert.Equal(11, lines.Length);
        Assert.Contains(",", lines[1].Split(';')[1]);
        Assert.Equal("2026-11-30 13:00:01.000", lines[1].Split(';')[4]);
        Assert.Equal(5, lines[1].Split(';').Length);

        // read back – from the file here, from the samples on another computer
        var samples = LogService.ReadSamples(LogService.Get(stopped.Id)!);
        Assert.Equal(Enumerable.Range(1, 10).Select(second => Start.AddSeconds(second)), samples.Times);
        Assert.Equal(temperatures, samples.Series[0].Values.Select(value => Math.Round(value, 3)), new RoundedComparer());
        var elsewhere = LogService.ReadSamples(stopped with { FileName = "" });
        Assert.Equal(samples.Times, elsewhere.Times);
        Assert.Equal(samples.Series[1].Values, elsewhere.Series[1].Values);

        // export, rename, delete with its file
        var export = Path.Combine(_data.Folder, "export.csv");
        LogService.Export(LogService.Get(stopped.Id)!, export);
        Assert.Equal(File.ReadAllText(stopped.FileName), File.ReadAllText(export));
        Assert.Equal("Mit Notiz", LogService.Update(stopped.Id, " Mit Notiz ", "4K").Name);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => LogService.Update(stopped.Id, "", "")).Field);
        Assert.Single(LogService.List(search: "notiz"));
        Assert.Empty(LogService.List(computerId: SampleData.MacBookId));
        LogService.Delete(stopped.Id);
        Assert.False(File.Exists(stopped.FileName));
        Assert.Empty(LogService.List());
        Assert.Empty(SettingsService.Get().LogFiles);
    }

    [Fact]
    public void A_log_of_another_computer_without_samples_can_be_listed_but_not_read()
    {
        SampleData.Create();
        var macLog = LogService.List(computerId: SampleData.MacBookId).Single();
        Assert.True(LogService.HasSamples(macLog));
        Assert.Equal(macLog.SampleCount, LogService.ReadSamples(macLog).Times.Count);
        var withoutSamples = macLog with { Samples = null };
        Assert.False(LogService.HasSamples(withoutSamples));
        Assert.Same(LogSamples.Empty, LogService.ReadSamples(withoutSamples));
        Assert.Contains("ANNAS-MACBOOK", Assert.Throws<BusinessException>(() => LogService.Export(withoutSamples, Path.Combine(_data.Folder, "x.csv"))).Message);
    }

    [Fact]
    public void A_log_needs_sensors_the_policy_and_ends_at_its_size_limit()
    {
        Assert.Throws<BusinessException>(() => LogService.Start());
        _data.UseDemo(ticks: 1, start: Start);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableLogging");
        Assert.Contains("DisableLogging", Assert.Throws<BusinessException>(() => LogService.Start()).Message);
        AccessPolicy.UsePolicyReaderForTests(_ => false);

        // every sensor that is not hidden: a hidden one stays out
        SensorPreferenceService.Set("demo/cpu/clock/core0", new SensorPreference { IsHidden = true });
        var log = LogService.Start(new LogOptions { IntervalMs = 250 });
        Assert.Equal(SensorHub.Current.Catalog.Sensors.Count - 1, log.Sensors.Count);
        Assert.DoesNotContain(log.Sensors, sensor => sensor.Key == "demo/cpu/clock/core0");
        Assert.StartsWith("Protokoll ", log.Name);
        LogService.Stop();

        // a log left open by a hard end gets its end at the next start
        var open = LogService.List().Single() with { End = null };
        SenseStore.Save(open);
        LogService.StartWithApp();
        Assert.NotNull(LogService.Get(open.Id)!.End);
    }

    // ---- Computers and preferences ---------------------------------------------------------------------------------------------

    [Fact]
    public void This_computer_writes_its_status_only_while_it_is_connected_and_sharing()
    {
        _data.UseDemo(ticks: 2, start: Start);
        Assert.False(ComputerService.ShareNow());
        Assert.Empty(ComputerService.List());

        var entry = ComputerService.BuildThisComputer();
        Assert.Equal(TestData.ComputerId, entry.Id);
        Assert.Equal("ANNA-PC", entry.Name);
        Assert.Equal("AMD Ryzen 9 7950X 16-Core Processor", entry.Cpu);
        Assert.Equal(64, entry.MemoryGb);
        Assert.Equal("Windows 11 Pro 24H2", entry.Os);
        Assert.Equal(SensorKind.Temperature, entry.Values[SensorRole.CpuTemperature].Kind);
        Assert.Equal(Math.Round(SensorHub.Current.ValueOf(SensorRole.CpuTemperature)!.Value, 3), entry.Values[SensorRole.CpuTemperature].Value);
        Assert.False(entry.Values.ContainsKey(SensorRole.BatteryCharge));

        // the same machine id is always the same computer, another one another
        Assert.Equal(ComputerService.IdFrom("4c4c4544-0042-3510-8051-b4c04f4e3732"), ComputerService.IdFrom(" 4C4C4544-0042-3510-8051-B4C04F4E3732 "));
        Assert.NotEqual(ComputerService.IdFrom("a"), ComputerService.IdFrom("b"));

        SampleData.Create();
        var mac = Assert.Single(ComputerService.List());
        Assert.Equal("ANNAS-MACBOOK", mac.Name);
        ComputerService.Delete(mac.Id);
        Assert.Empty(ComputerService.List());
        Assert.Throws<BusinessException>(() => ComputerService.Delete(mac.Id));
    }

    [Fact]
    public void Sensor_preferences_keep_names_favourites_in_their_order_and_at_most_four_in_the_tray()
    {
        _data.UseDemo(ticks: 1, start: Start);
        var catalog = SensorHub.Current.Catalog;
        SensorPreferenceService.SetFavorite("demo/gpu/temperature/core", true);
        SensorPreferenceService.SetFavorite("demo/cpu/temperature/package", true);
        SensorPreferenceService.SetFavorite("demo/memory/load/0", true);
        Assert.Equal(["demo/gpu/temperature/core", "demo/cpu/temperature/package", "demo/memory/load/0"], SensorPreferenceService.Favorites(catalog).Select(sensor => sensor.Key));
        SensorPreferenceService.MoveFavorite("demo/memory/load/0", 0);
        Assert.Equal(["demo/memory/load/0", "demo/gpu/temperature/core", "demo/cpu/temperature/package"], SensorPreferenceService.Favorites(catalog).Select(sensor => sensor.Key));
        SensorPreferenceService.SetFavorite("demo/gpu/temperature/core", false);
        Assert.Equal(2, SensorPreferenceService.Favorites(catalog).Count);

        SensorPreferenceService.Set("demo/cpu/temperature/package", SensorPreferenceService.Of("demo/cpu/temperature/package") with { CustomName = " CPU " });
        Assert.Equal("CPU", SensorPreferenceService.DisplayName(catalog.Find("demo/cpu/temperature/package")!));
        Assert.Equal("GPU-Kern", SensorPreferenceService.DisplayName(catalog.Find("demo/gpu/temperature/core")!));
        Assert.Equal("CustomName", Assert.Throws<BusinessException>(() => SensorPreferenceService.Set("x", new SensorPreference { CustomName = new string('a', 81) })).Field);

        foreach (var key in new[] { "demo/cpu/temperature/package", "demo/gpu/temperature/core", "demo/cpu/load/total", "demo/gpu/load/core" })
        {
            SensorPreferenceService.Set(key, SensorPreferenceService.Of(key) with { ShowInTray = true });
        }

        Assert.Equal("ShowInTray", Assert.Throws<BusinessException>(() => SensorPreferenceService.Set("demo/memory/load/0", new SensorPreference { ShowInTray = true })).Field);
        Assert.Equal(4, SensorPreferenceService.TraySensors(catalog).Count);
        Assert.Equal("demo/cpu/temperature/package", SensorPreferenceService.TraySensors(catalog)[0].Key);

        SensorPreferenceService.SetCompact(new CompactOptions { Columns = 2 });
        Assert.Throws<BusinessException>(() => SensorPreferenceService.SetCompact(new CompactOptions { Columns = 4 }));

        // two sensors in the tray belong to hardware that is gone (a swapped graphics card): they no longer block the tray
        foreach (var key in new[] { "demo/cpu/load/total", "demo/gpu/load/core" })
        {
            SensorPreferenceService.Set(key, SensorPreferenceService.Of(key) with { ShowInTray = false });
        }

        foreach (var gone in new[] { "/gpu-nvidia/0/temperature/0", "/gpu-nvidia/0/load/0" })
        {
            SenseStore.Save(SensorPreferenceService.Get() with
            {
                Sensors = new Dictionary<string, SensorPreference>(SensorPreferenceService.Get().Sensors) { [gone] = new() { ShowInTray = true } },
            });
            SensorPreferenceService.ResetForTests();
        }

        SensorPreferenceService.Set("demo/memory/load/0", SensorPreferenceService.Of("demo/memory/load/0") with { ShowInTray = true });
        SensorPreferenceService.Set("demo/cpu/load/total", SensorPreferenceService.Of("demo/cpu/load/total") with { ShowInTray = true });
        Assert.Equal(4, SensorPreferenceService.TraySensors(catalog).Count);
        Assert.Equal("ShowInTray", Assert.Throws<BusinessException>(() => SensorPreferenceService.Set("demo/gpu/load/core", new SensorPreference { ShowInTray = true })).Field);

        // a favourite of hardware that is gone keeps its place, the index counts what the list shows
        SenseStore.Save(SensorPreferenceService.Get() with
        {
            Sensors = new Dictionary<string, SensorPreference>(SensorPreferenceService.Get().Sensors)
            {
                ["/gpu-nvidia/0/temperature/0"] = new() { ShowInTray = true, IsFavorite = true, FavoriteOrder = -1 },
            },
        });
        SensorPreferenceService.ResetForTests();
        SensorPreferenceService.SetFavorite("demo/gpu/temperature/core", true);
        Assert.Equal(["demo/memory/load/0", "demo/cpu/temperature/package", "demo/gpu/temperature/core"], SensorPreferenceService.Favorites(catalog).Select(sensor => sensor.Key));
        SensorPreferenceService.MoveFavorite("demo/memory/load/0", 1);
        Assert.Equal(["demo/cpu/temperature/package", "demo/memory/load/0", "demo/gpu/temperature/core"], SensorPreferenceService.Favorites(catalog).Select(sensor => sensor.Key));

        // they live in the synced row of this computer and come back from the store
        SensorPreferenceService.ResetForTests();
        SenseStore.Close();
        var stored = SensorPreferenceService.Get();
        Assert.Equal(TestData.ComputerId, stored.Id);
        Assert.Equal(2, stored.Compact.Columns);
        Assert.Equal("CPU", stored.Sensors["demo/cpu/temperature/package"].CustomName);
    }

    // ---- Settings and policies ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_settings_are_checked_before_they_are_saved()
    {
        var defaults = SettingsService.Get();
        Assert.Equal((1000, 10, 5, TemperatureUnit.Celsius), (defaults.PollingIntervalMs, defaults.HistoryMinutes, defaults.ShareStatusMinutes, defaults.TemperatureUnit));
        Assert.Equal((2000, true, 200, false), (defaults.Logging.IntervalMs, defaults.Logging.DecimalComma, defaults.Logging.MaxFileMegabytes, defaults.Logging.StartAtLaunch));
        Assert.Equal((true, 0.92, CompactSize.Medium, true), (defaults.Compact.AlwaysOnTop, defaults.Compact.Opacity, defaults.Compact.Size, defaults.Compact.ShowGraphs));

        Assert.Equal("PollingIntervalMs", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { PollingIntervalMs = 100 })).Field);
        Assert.Equal("HistoryMinutes", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { HistoryMinutes = 0 })).Field);
        Assert.Equal("ShareStatusMinutes", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { ShareStatusMinutes = 3 })).Field);
        Assert.Equal("CompactOpacity", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Compact = settings.Compact with { Opacity = 0.3 } })).Field);
        Assert.Equal("LogFolder", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Logging = settings.Logging with { Folder = "relativ" } })).Field);
        Assert.Equal("LogIntervalMs", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Logging = settings.Logging with { IntervalMs = 10 } })).Field);
        Assert.Equal("LogMaxFileMegabytes", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Logging = settings.Logging with { MaxFileMegabytes = 1 } })).Field);

        var folder = Path.Combine(_data.Folder, "Protokolle");
        SettingsService.Update(settings => settings with { PollingIntervalMs = 2000, Logging = settings.Logging with { Folder = folder } });
        SettingsStore.Reset();
        Assert.Equal(2000, SettingsService.Get().PollingIntervalMs);
        Assert.Equal(folder, SettingsService.SensorLogFolder());

        // the position of the compact view is remembered without the configuration lock, and a settings change keeps it
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        SettingsService.RememberCompactPosition(1600, 40);
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark }));
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        SettingsService.Update(settings => settings with { Compact = settings.Compact with { X = 0, Y = 0, ShowGraphs = false } });
        Assert.Equal((1600d, 40d, false), (SettingsService.Get().Compact.X!.Value, SettingsService.Get().Compact.Y!.Value, SettingsService.Get().Compact.ShowGraphs));
    }

    [Fact]
    public void The_window_place_and_mode_are_remembered_and_a_strange_mode_is_normal()
    {
        Assert.Equal((null, null, "Normal"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        SettingsService.Remember(settings => settings with { WindowX = -1800, WindowY = 120, WindowMode = "Maximized" });
        Assert.Equal((-1800, 120, "Maximized"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        SettingsService.Remember(settings => settings with { WindowMode = "Minimized" });
        Assert.Equal("Normal", SettingsService.Get().WindowMode);
    }

    [Fact]
    public void The_policies_are_checked_by_the_business_layer()
    {
        Assert.False(AccessPolicy.IsAnySet);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableSensorService");
        Assert.True(AccessPolicy.IsAnySet);
        Assert.Contains("DisableSensorService", Assert.Throws<BusinessException>(() => SensorServiceManager.InstallAsync("ThixSense.exe").GetAwaiter().GetResult()).Message);
        Assert.Throws<BusinessException>(() => ElevationService.RunAsync(new ElevatedJob(ElevatedJobKind.InstallSensorService), "ThixSense.exe").GetAwaiter().GetResult());

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableStatusSharing");
        Assert.False(ComputerService.IsSharing);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        Assert.Throws<BusinessException>(() => ComputerService.Delete(Guid.NewGuid()));
        AccessPolicy.UsePolicyReaderForTests(_ => false);

        // the sensor service is still in work: its state says so, and nothing is installed
        var status = SensorServiceManager.GetStatus();
        Assert.Equal(OperatingSystem.IsWindows() ? SensorServiceState.NotInstalled : SensorServiceState.NotSupported, status.Service);
        Assert.Contains(AccessPolicy.Names, name => name == "DisableLogging");
    }

    [Fact]
    public void The_system_summary_makes_a_report_and_the_json_keeps_everything()
    {
        var summary = SystemInfoService.Get();
        Assert.Equal("AMD Ryzen 9 7950X 16-Core Processor", summary.Cpu!.Name);
        var report = SystemInfoService.Report(summary);
        Assert.Contains("Prozessor: AMD Ryzen 9 7950X 16-Core Processor", report);
        Assert.Contains("Grafik: NVIDIA GeForce RTX 4080 (16,0 GB)", report);
        Assert.Contains("Arbeitsspeicher: 64,0 GB DDR5", report);
        Assert.Contains("Modul P0 CHANNEL A / DIMM_A2: 32,0 GB, DDR5, DIMM, 6000 MT/s, 2 (Dual Rank), G.Skill, F5-6000J3038F16G", report);
        Assert.Contains("Laufwerk: Samsung SSD 990 PRO 2TB", report);

        var json = JsonSerializer.Serialize(summary, SenseStore.Json);
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<SystemSummary>(json, SenseStore.Json), SenseStore.Json));
        Assert.Null(new BatterySummary(null, 50_000).HealthPercent);
        Assert.Equal(50, new BatterySummary(100_000, 50_000).HealthPercent);
    }

    /// <summary>Doubles compared at three decimals (what the CSV keeps).</summary>
    private sealed class RoundedComparer : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(Math.Round(x, 3) - Math.Round(y, 3)) < 0.0015;

        public int GetHashCode(double obj) => 0;
    }
}
