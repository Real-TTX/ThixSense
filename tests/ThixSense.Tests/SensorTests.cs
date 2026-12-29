using System.Diagnostics;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;

namespace ThixSense.Tests;

/// <summary>
/// The sensor hub against scripted sources (statistics, reset, the history window, discovering again, a source that throws, its own thread), the
/// demo computers (deterministic, plausible, the roles), the formatting of values (German numbers, °F, units, data rates) and the alerts that the
/// hub evaluates. No test reads a real sensor.
/// </summary>
public sealed class SensorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    // ---- The hub ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_hub_keeps_current_minimum_maximum_average_and_count_of_every_sensor()
    {
        var source = new ScriptedSource();
        source.Values.Enqueue(new() { ["cpu/temp"] = 40, ["cpu/load"] = 10 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 60, ["cpu/load"] = 30 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 50 });
        SensorHub.UseSourceForTests(source);

        Tick(3);
        var temperature = SensorHub.Current.StatsOf("cpu/temp")!.Value;
        Assert.Equal(new SensorStats(50, 40, 60, 50, 3), temperature);
        Assert.Equal(50, SensorHub.Current.ValueOf("cpu/temp"));

        // the load had no value in the last tick: it is not current any more, its statistics stay
        var load = SensorHub.Current.StatsOf("cpu/load")!.Value;
        Assert.False(load.HasCurrent);
        Assert.Equal((10, 30, 20, 2), (load.Minimum, load.Maximum, load.Average, load.Count));
        Assert.Null(SensorHub.Current.ValueOf("cpu/load"));
        Assert.Null(SensorHub.Current.ValueOf(SensorRole.CpuLoad));
        Assert.Equal(2, SensorHub.Current.Catalog.Sensors.Count);
        Assert.Equal(SourceState.Full, SensorHub.Current.Status.State);
        Assert.Equal(1, source.DiscoverCount);
    }

    [Fact]
    public void A_sensor_without_a_value_is_an_empty_cell_in_the_log_and_never_a_stale_number()
    {
        var source = new ScriptedSource();
        source.Values.Enqueue(new() { ["cpu/temp"] = 40, ["cpu/load"] = 10 });
        SensorHub.UseSourceForTests(source);
        Tick(1);
        LogService.Start(new LogOptions { SensorKeys = ["cpu/temp", "cpu/load"], IntervalMs = 1000, DecimalComma = false });
        source.Values.Enqueue(new() { ["cpu/temp"] = 41, ["cpu/load"] = 12 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 42 });
        Tick(2, from: 1);
        var log = LogService.Stop()!;

        var lines = File.ReadAllLines(log.FileName);
        Assert.Equal(3, lines.Length);
        Assert.Equal(["41", "12"], lines[1].Split(';')[1..3]);
        Assert.Equal(["42", ""], lines[2].Split(';')[1..3]);
        Assert.Equal(2, log.SampleCount);
        Assert.Equal((12d, 12d, 12d), (log.Sensors[1].Minimum, log.Sensors[1].Maximum, log.Sensors[1].Average));
        var samples = LogService.ReadSamples(LogService.Get(log.Id)!);
        Assert.True(double.IsNaN(samples.Series[1].Values[1]));
    }

    [Fact]
    public void A_failed_tick_leaves_no_current_value()
    {
        var source = new ScriptedSource();
        source.Values.Enqueue(new() { ["cpu/temp"] = 40 });
        SensorHub.UseSourceForTests(source);
        Tick(1);
        source.ThrowOnPoll = 1;
        Tick(1, from: 1);
        Assert.Equal(SourceState.Unavailable, SensorHub.Current.Status.State);
        Assert.Null(SensorHub.Current.ValueOf("cpu/temp"));
        Assert.Equal(40, SensorHub.Current.StatsOf("cpu/temp")!.Value.Maximum);
    }

    [Fact]
    public void The_status_of_a_snapshot_is_the_one_after_the_source_was_called()
    {
        var source = new ScriptedSource { StatusBeforeDiscovery = new SourceStatus("Test", SourceState.Unavailable, "Wird gestartet …") };
        source.Values.Enqueue(new() { ["cpu/temp"] = 40 });
        SensorHub.UseSourceForTests(source);
        Assert.Equal("Wird gestartet …", SensorHub.Current.Status.Message);
        var first = SensorHub.PollOnceForTests();
        Assert.Equal(SourceState.Full, first.Status.State);
        Assert.Equal(40, first.ValueOf("cpu/temp"));
    }

    [Fact]
    public void Resetting_starts_the_statistics_anew_from_the_current_value()
    {
        var source = new ScriptedSource();
        source.Values.Enqueue(new() { ["cpu/temp"] = 80 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 45 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 50 });
        SensorHub.UseSourceForTests(source);
        Tick(2);
        SensorSnapshot? raised = null;
        void OnUpdated(object? sender, SensorSnapshot snapshot) => raised = snapshot;
        SensorHub.Updated += OnUpdated;
        try
        {
            SensorHub.ResetStatistics();
        }
        finally
        {
            SensorHub.Updated -= OnUpdated;
        }

        Assert.Equal(new SensorStats(45, 45, 45, 45, 1), SensorHub.Current.StatsOf("cpu/temp"));
        Assert.Equal(new SensorStats(45, 45, 45, 45, 1), raised?.StatsOf("cpu/temp"));
        Tick(1, from: 2);
        Assert.Equal(new SensorStats(50, 45, 50, 47.5, 2), SensorHub.Current.StatsOf("cpu/temp"));

        // the history stays: every value of the three ticks
        Assert.Equal([80, 45, 50], SensorHub.History("cpu/temp").Select(entry => entry.Value));
    }

    [Fact]
    public void The_history_reaches_back_as_many_minutes_as_the_setting_says()
    {
        SettingsService.Update(settings => settings with { HistoryMinutes = 1 });
        SensorHub.UseSourceForTests(new DemoSensorSource());
        Tick(90);
        var history = SensorHub.History("demo/cpu/temperature/package");
        Assert.Equal(61, history.Count);
        Assert.Equal(Start.AddSeconds(29), history[0].Time);
        Assert.Equal(Start.AddSeconds(89), history[^1].Time);
        Assert.Equal(SensorHub.Current.ValueOf("demo/cpu/temperature/package"), history[^1].Value);
        Assert.Empty(SensorHub.History("no/such/sensor"));

        // the statistics count every tick, not only the window
        Assert.Equal(90, SensorHub.Current.StatsOf("demo/cpu/temperature/package")!.Value.Count);
    }

    [Fact]
    public void When_the_hardware_changes_the_hub_discovers_again_and_forgets_what_is_gone()
    {
        var source = new ScriptedSource();
        source.Sensors.RemoveAll(sensor => sensor.Key == "cpu/load");
        source.Sensors.Add(new SensorInfo("ext/temp", "ext", "Externe SSD", SensorKind.Temperature));
        source.Values.Enqueue(new() { ["cpu/temp"] = 40, ["ext/temp"] = 30 });
        SensorHub.UseSourceForTests(source);
        Tick(1);
        var first = SensorHub.Current.Catalog;
        Assert.Equal(2, first.Sensors.Count);

        // the external drive is unplugged: Poll says so, the hub discovers again and polls once more
        source.Sensors.RemoveAll(sensor => sensor.Key == "ext/temp");
        source.ChangeOnNextPoll = true;
        source.Values.Enqueue(new() { ["cpu/temp"] = 41, ["ext/temp"] = 30 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 42 });
        Tick(1, from: 1);
        var second = SensorHub.Current;
        Assert.Equal(2, source.DiscoverCount);
        Assert.True(second.Catalog.Version > first.Version);
        Assert.Single(second.Catalog.Sensors);
        Assert.Null(second.StatsOf("ext/temp"));
        Assert.Equal(new SensorStats(42, 40, 42, 41, 2), second.StatsOf("cpu/temp"));

        // nothing changed: the same catalog (reference) from tick to tick
        source.Values.Enqueue(new() { ["cpu/temp"] = 43 });
        Tick(1, from: 2);
        Assert.Same(second.Catalog, SensorHub.Current.Catalog);
    }

    [Fact]
    public void A_source_that_throws_is_logged_and_tried_again_and_never_ends_the_hub()
    {
        var source = new ScriptedSource();
        source.Values.Enqueue(new() { ["cpu/temp"] = 40 });
        SensorHub.UseSourceForTests(source);
        Tick(1);

        // the first failure is tried again at the next tick, a second one only after 5 s
        source.ThrowOnPoll = 2;
        Tick(2, from: 1);
        var failed = SensorHub.Current;
        Assert.Equal(SourceState.Unavailable, failed.Status.State);
        Assert.Contains("Sensor gone", failed.Status.Message);
        Assert.Equal((40d, 40d, 40d, 1L), (failed.StatsOf("cpu/temp")!.Value.Minimum, failed.StatsOf("cpu/temp")!.Value.Maximum,
            failed.StatsOf("cpu/temp")!.Value.Average, failed.StatsOf("cpu/temp")!.Value.Count));
        Assert.Equal(3, source.PollCount);

        source.Values.Enqueue(new() { ["cpu/temp"] = 50 });
        Tick(4, from: 3);
        Assert.Equal(3, source.PollCount);
        Assert.Equal(SourceState.Unavailable, SensorHub.Current.Status.State);

        // then it works again – with a new discovery
        Tick(1, from: 7);
        Assert.Equal(SourceState.Full, SensorHub.Current.Status.State);
        Assert.Equal(new SensorStats(50, 40, 50, 45, 2), SensorHub.Current.StatsOf("cpu/temp"));
        Assert.True(source.DiscoverCount >= 2);

        // a source that keeps failing is asked every 30 s from the fifth failure on
        Assert.Equal(TimeSpan.Zero, SensorHub.RetryDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(5), SensorHub.RetryDelay(4));
        Assert.Equal(TimeSpan.FromSeconds(30), SensorHub.RetryDelay(5));
    }

    [Fact]
    public async Task A_source_that_hangs_never_blocks_the_history_the_reset_or_the_stop()
    {
        SettingsService.Update(settings => settings with { PollingIntervalMs = 250 });
        using var source = new HangingSource();
        SensorHub.Start(source);
        Assert.True(source.Entered.Wait(TimeSpan.FromSeconds(10)));

        // the hub thread is inside Poll: the UI's calls answer at once
        var watch = Stopwatch.StartNew();
        Assert.Single(SensorHub.History("cpu/temp"));
        SensorHub.ResetStatistics();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"took {watch.Elapsed}");

        // Stop waits for the call to end before it disposes the source
        var stopping = Task.Run(SensorHub.Stop);
        Assert.NotSame(stopping, await Task.WhenAny(stopping, Task.Delay(300)));
        Assert.False(source.IsDisposed);
        source.Release.Set();
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(source.IsDisposed);
        Assert.False(source.WasDisposedWhilePolling);
        Assert.False(SensorHub.IsRunning);
    }

    [Fact]
    public async Task A_source_that_never_returns_is_left_behind_and_the_hub_stops_anyway()
    {
        SettingsService.Update(settings => settings with { PollingIntervalMs = 250 });
        using var source = new HangingSource();
        SensorHub.Start(source);
        Assert.True(source.Entered.Wait(TimeSpan.FromSeconds(10)));
        try
        {
            var stopping = Task.Run(SensorHub.Stop);
            await stopping.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(SensorHub.Source);
            Assert.Same(SensorSnapshot.Empty, SensorHub.Current);
            Assert.False(source.IsDisposed);
        }
        finally
        {
            source.Release.Set();
        }
    }

    [Fact]
    public void A_long_history_at_a_short_interval_is_thinned_and_keeps_the_latest_value()
    {
        SettingsService.Update(settings => settings with { HistoryMinutes = SettingsService.MaxHistoryMinutes });
        var source = new ScriptedSource();
        SensorHub.UseSourceForTests(source);
        var ticks = SettingsService.MaxHistoryMinutes * 60 * 4 + 400;
        for (var tick = 0; tick < ticks; tick++)
        {
            source.Values.Enqueue(new() { ["cpu/temp"] = 40 + tick % 50 });
            AppClock.Pin(Start.AddMilliseconds(tick * 250));
            SensorHub.PollOnceForTests();
        }

        var history = SensorHub.History("cpu/temp");
        Assert.InRange(history.Count, SensorHub.MaxHistoryPoints * 9 / 10, SensorHub.MaxHistoryPoints + 2);
        Assert.True(history.Zip(history.Skip(1)).All(pair => pair.First.Time < pair.Second.Time));
        Assert.Equal(SensorHub.Current.ValueOf("cpu/temp"), history[^1].Value);
        Assert.Equal(Start.AddMilliseconds((ticks - 1) * 250), history[^1].Time);
        Assert.True(history[0].Time >= SensorHub.Current.Time - SensorHub.HistoryWindow);

        // a shorter window applies at the next tick
        SettingsService.Update(settings => settings with { HistoryMinutes = 1 });
        source.Values.Enqueue(new() { ["cpu/temp"] = 45 });
        AppClock.Pin(Start.AddMilliseconds(ticks * 250));
        SensorHub.PollOnceForTests();
        Assert.True(SensorHub.History("cpu/temp")[0].Time >= SensorHub.Current.Time - TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void The_hub_polls_on_its_own_thread_and_raises_updated_there()
    {
        SettingsService.Update(settings => settings with { PollingIntervalMs = 250 });
        var ticks = new List<int>();
        using var gate = new SemaphoreSlim(0);
        void OnUpdated(object? sender, SensorSnapshot snapshot)
        {
            lock (ticks)
            {
                ticks.Add(Environment.CurrentManagedThreadId);
            }

            gate.Release();
        }

        SensorHub.Updated += OnUpdated;
        try
        {
            SensorHub.Start(new DemoSensorSource());
            Assert.True(SensorHub.IsRunning);
            Assert.True(gate.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(gate.Wait(TimeSpan.FromSeconds(10)));
            SensorHub.Stop();
        }
        finally
        {
            SensorHub.Updated -= OnUpdated;
        }

        Assert.False(SensorHub.IsRunning);
        Assert.Null(SensorHub.Source);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, ticks);
        Assert.Equal(TimeSpan.FromMilliseconds(250), SensorHub.Interval);
    }

    [Fact]
    public void Without_a_source_for_this_system_the_hub_says_so()
    {
        // the platform source: a test host on Windows never opens real sensors (NullSensorSource); on macOS and Linux it is the real source (CI's VM)
        using (var platform = SensorSources.Create(demo: false))
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.IsNotType<NullSensorSource>(platform);
            }
            else
            {
                Assert.IsType<NullSensorSource>(platform);
            }
        }

        Assert.IsType<DemoSensorSource>(SensorSources.Create(demo: true));
        Assert.True(SensorSources.IsDemoRequested(["--autostart", SensorSources.DemoArgument]));

        SensorHub.UseSourceForTests(new NullSensorSource());
        var snapshot = SensorHub.PollOnceForTests();
        Assert.Equal(SourceState.Unavailable, snapshot.Status.State);
        Assert.Equal("Keine Sensorquelle", snapshot.Status.Message);
        Assert.Empty(snapshot.Catalog.Sensors);
    }

    // ---- The demo computers ---------------------------------------------------------------------------------------------------

    [Fact]
    public void The_demo_desktop_has_every_sensor_of_a_real_one_with_plausible_values_and_one_sensor_per_role()
    {
        var moment = Start;
        using var source = new DemoSensorSource(DemoComputer.Desktop, () => moment);
        var catalog = source.Discover();
        Assert.Equal("ANNA-PC", source.ComputerName);
        Assert.Contains(catalog.Hardware, hardware => hardware is { Name: "AMD Ryzen 9 7950X", Kind: HardwareKind.Cpu });
        Assert.Contains(catalog.Hardware, hardware => hardware is { Name: "NVIDIA GeForce RTX 4080", Kind: HardwareKind.Gpu });
        Assert.Contains(catalog.Hardware, hardware => hardware is { Name: "Nuvoton NCT6799D", Kind: HardwareKind.Controller, ParentKey: "demo/mainboard" });
        Assert.Equal(2, catalog.Hardware.Count(hardware => hardware.Kind == HardwareKind.Storage));
        Assert.Equal(16, catalog.SensorsOf("demo/cpu").Count(sensor => sensor.Kind == SensorKind.Clock && sensor.Name.StartsWith("Kern ", StringComparison.Ordinal) && sensor.Key.Contains("/clock/core", StringComparison.Ordinal)));
        Assert.All(catalog.Sensors, sensor => Assert.NotNull(catalog.FindHardware(sensor.HardwareKey)));
        Assert.Equal(catalog.Sensors.Count, catalog.Sensors.Select(sensor => sensor.Key).Distinct().Count());

        // every role at most once; the desktop has these
        var roles = catalog.Sensors.Where(sensor => sensor.Role != SensorRole.None).Select(sensor => sensor.Role).ToList();
        Assert.Equal(roles.Count, roles.Distinct().Count());
        foreach (var role in new[] { SensorRole.CpuTemperature, SensorRole.CpuLoad, SensorRole.CpuPower, SensorRole.CpuClock, SensorRole.GpuTemperature,
                     SensorRole.GpuLoad, SensorRole.GpuPower, SensorRole.MemoryLoad, SensorRole.MemoryUsed, SensorRole.DriveTemperature, SensorRole.NetworkDownload,
                     SensorRole.NetworkUpload, SensorRole.FanSpeed, SensorRole.MotherboardTemperature })
        {
            Assert.NotNull(catalog.FindRole(role));
        }

        Assert.Null(catalog.FindRole(SensorRole.BatteryCharge));

        // a working day in steps of 37 s: every value in its range
        for (var step = 0; step < 2400; step++)
        {
            moment = Start.AddSeconds(step * 37);
            var values = new Dictionary<string, double>();
            Assert.True(source.Poll(values));
            Assert.Equal(catalog.Sensors.Count, values.Count);
            foreach (var sensor in catalog.Sensors)
            {
                AssertPlausible(sensor, values[sensor.Key]);
            }
        }
    }

    [Fact]
    public void The_demo_is_a_function_of_the_time_and_moves_smoothly()
    {
        var moment = Start;
        using var first = new DemoSensorSource(DemoComputer.Desktop, () => moment);
        using var second = new DemoSensorSource(DemoComputer.Desktop, () => moment);
        var a = new Dictionary<string, double>();
        var b = new Dictionary<string, double>();
        first.Poll(a);
        second.Poll(b);
        Assert.Equal(a, b);

        // one second later the CPU temperature moved, but only a little; over minutes it covers a range
        var temperatures = new List<double>();
        for (var offset = 0; offset < 900; offset++)
        {
            moment = Start.AddSeconds(offset);
            var values = new Dictionary<string, double>();
            first.Poll(values);
            temperatures.Add(values["demo/cpu/temperature/package"]);
        }

        Assert.True(temperatures.Zip(temperatures.Skip(1)).All(pair => Math.Abs(pair.First - pair.Second) < 8), "a jump of more than 8 °C in one second");
        Assert.True(temperatures.Max() - temperatures.Min() > 8, "the temperature hardly moves");
    }

    [Fact]
    public void The_demo_macbook_has_its_clusters_and_a_battery()
    {
        var moment = Start;
        using var source = new DemoSensorSource(DemoComputer.MacBook, () => moment);
        var catalog = source.Discover();
        Assert.Equal("ANNAS-MACBOOK", source.ComputerName);
        Assert.Contains(catalog.Hardware, hardware => hardware is { Name: "Apple M3 Pro", Kind: HardwareKind.Cpu });
        Assert.Contains(catalog.Hardware, hardware => hardware.Kind == HardwareKind.Battery);
        Assert.Contains(catalog.Sensors, sensor => sensor.Name == "P-Cluster" && sensor.Kind == SensorKind.Temperature);
        Assert.Contains(catalog.Sensors, sensor => sensor.Name == "E-Cluster" && sensor.Kind == SensorKind.Clock);
        Assert.Contains(catalog.Sensors, sensor => sensor.Name == "Ladezyklen");
        foreach (var role in new[] { SensorRole.BatteryCharge, SensorRole.BatteryPower, SensorRole.SystemPower, SensorRole.CpuTemperature, SensorRole.GpuPower })
        {
            Assert.NotNull(catalog.FindRole(role));
        }

        for (var step = 0; step < 600; step++)
        {
            moment = Start.AddSeconds(step * 53);
            var values = new Dictionary<string, double>();
            source.Poll(values);
            foreach (var sensor in catalog.Sensors)
            {
                AssertPlausible(sensor, values[sensor.Key]);
            }
        }

        Assert.Equal(212, source.Summary.Battery!.Cycles);
        Assert.Equal(6, source.Summary.Cpu!.PerformanceCores);
    }

    // ---- Formatting -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(SensorKind.Temperature, 54.2, "54 °C")]
    [InlineData(SensorKind.Clock, 4812.4, "4.812 MHz")]
    [InlineData(SensorKind.Power, 65.32, "65,3 W")]
    [InlineData(SensorKind.Voltage, 1.25, "1,250 V")]
    [InlineData(SensorKind.Fan, 1250, "1.250 U/min")]
    [InlineData(SensorKind.Throughput, 13_002_342, "12,4 MB/s")]
    [InlineData(SensorKind.Throughput, 512, "512 B/s")]
    [InlineData(SensorKind.Throughput, 1536, "1,5 KB/s")]
    [InlineData(SensorKind.Throughput, 2_600_000_000, "2,4 GB/s")]
    [InlineData(SensorKind.Load, 45.4, "45 %")]
    [InlineData(SensorKind.Load, 4.5, "4,5 %")]
    [InlineData(SensorKind.Data, 15.94, "15,9 GB")]
    [InlineData(SensorKind.Data, 2048, "2,00 TB")]
    [InlineData(SensorKind.SmallData, 9600, "9.600 MB")]
    [InlineData(SensorKind.Current, 1.5, "1,50 A")]
    [InlineData(SensorKind.Factor, 1.02, "1,02 ×")]
    [InlineData(SensorKind.Factor, 12.5, "12,5 ×")]
    [InlineData(SensorKind.Factor, 212, "212")]
    [InlineData(SensorKind.Factor, 145_192, "145.192")]
    [InlineData(SensorKind.TimeSpan, 7500, "2 Std. 5 Min.")]
    [InlineData(SensorKind.TimeSpan, 359_940, "99 Std. 59 Min.")]
    [InlineData(SensorKind.TimeSpan, 12_648 * 3600d, "12.648 Std.")]
    [InlineData(SensorKind.TimeSpan, double.PositiveInfinity, "–")]
    [InlineData(SensorKind.Temperature, double.NaN, "–")]
    public void Values_read_in_german_with_their_unit(SensorKind kind, double value, string expected) =>
        Assert.Equal(expected, SensorFormat.Value(kind, value, TemperatureUnit.Celsius));

    [Fact]
    public void Temperatures_can_be_shown_and_typed_in_fahrenheit()
    {
        Assert.Equal("129 °F", SensorFormat.Value(SensorKind.Temperature, 54, TemperatureUnit.Fahrenheit));
        Assert.Equal("32 °F", SensorFormat.Value(SensorKind.Temperature, 0, TemperatureUnit.Fahrenheit));
        Assert.Equal(90, SensorFormat.ToBase(SensorKind.Temperature, 194, TemperatureUnit.Fahrenheit), 6);
        Assert.Equal(194, SensorFormat.FromBase(SensorKind.Temperature, 90, TemperatureUnit.Fahrenheit), 6);
        Assert.Equal(65.3, SensorFormat.ToBase(SensorKind.Power, 65.3, TemperatureUnit.Fahrenheit));
        Assert.Equal("°F", SensorFormat.Unit(SensorKind.Temperature, TemperatureUnit.Fahrenheit));

        // the setting of this computer
        Assert.Equal("54 °C", SensorFormat.Value(SensorKind.Temperature, 54));
        SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Fahrenheit });
        Assert.Equal("129 °F", SensorFormat.Value(new SensorInfo("k", "h", "CPU", SensorKind.Temperature), 54));
        Assert.Equal("°F", SensorFormat.Unit(SensorKind.Temperature));
        Assert.Equal(90, SensorFormat.ToBase(SensorKind.Temperature, 194), 6);
    }

    [Fact]
    public void Every_kind_has_a_unit_and_a_german_name()
    {
        foreach (var kind in Enum.GetValues<SensorKind>())
        {
            Assert.NotEmpty(SensorFormat.KindName(kind));
            Assert.NotEmpty(SensorUnits.BaseUnit(kind));
            Assert.NotEmpty(SensorFormat.Unit(kind, TemperatureUnit.Celsius));
        }

        Assert.Equal("U/min", SensorFormat.Unit(SensorKind.Fan, TemperatureUnit.Celsius));
        Assert.Equal("RPM", SensorUnits.BaseUnit(SensorKind.Fan));
        Assert.All(Enum.GetValues<HardwareKind>(), kind => Assert.NotEmpty(SensorFormat.HardwareKindName(kind)));
        Assert.All(Enum.GetValues<SensorRole>().Where(role => role != SensorRole.None), role => Assert.NotEmpty(SensorFormat.RoleName(role)));
        Assert.Equal(SensorKind.Temperature, SensorFormat.KindOf(SensorRole.CpuTemperature));
        Assert.Equal(SensorKind.Throughput, SensorFormat.KindOf(SensorRole.NetworkDownload));
        Assert.Equal("Prozessor", SensorFormat.HardwareKindName(HardwareKind.Cpu));
    }

    // ---- Alerts -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_alert_fires_after_its_duration_rearms_when_the_value_is_back_and_waits_for_its_cooldown()
    {
        var source = new ScriptedSource();
        SensorHub.UseSourceForTests(source);
        var rule = AlertService.Create(new AlertInput
        {
            Name = "CPU zu heiß", Role = SensorRole.CpuTemperature, Comparison = AlertComparison.Above, Threshold = 90, DurationSeconds = 10, CooldownMinutes = 1,
        });
        var fired = new List<AlertEvent>();
        void OnFired(object? sender, AlertEvent alert) => fired.Add(alert);
        AlertService.Fired += OnFired;
        try
        {
            // 95 °C for 9 s: not yet; at 10 s it fires once, and not again while it stays hot
            Run(source, [95, 95, 95, 95, 95, 95, 95, 95, 95, 95], from: 0);
            Assert.Empty(fired);
            Run(source, [95, 96, 97], from: 10);
            var alert = Assert.Single(fired);
            Assert.Equal(rule.Id, alert.Rule.Id);
            Assert.Equal("cpu/temp", alert.Sensor.Key);
            Assert.Equal(95, alert.Value);
            Assert.Contains(rule.Id, AlertService.ActiveRules());

            // back below for 10 s: rearmed – but hot again within the minute of cooldown: no second notification
            Run(source, Enumerable.Repeat(70d, 11).ToList(), from: 13);
            Assert.DoesNotContain(rule.Id, AlertService.ActiveRules());
            Run(source, Enumerable.Repeat(95d, 12).ToList(), from: 24);
            Assert.Single(fired);

            // after the cooldown it fires again
            Run(source, Enumerable.Repeat(70d, 11).ToList(), from: 36);
            Run(source, Enumerable.Repeat(95d, 12).ToList(), from: 90);
            Assert.Equal(2, fired.Count);
        }
        finally
        {
            AlertService.Fired -= OnFired;
        }
    }

    [Fact]
    public void An_alert_of_another_computer_or_a_disabled_one_never_fires_here()
    {
        var source = new ScriptedSource();
        SensorHub.UseSourceForTests(source);
        AlertService.Create(new AlertInput
        {
            Name = "Anderer Computer", Role = SensorRole.CpuTemperature, Threshold = 50, DurationSeconds = 0, ComputerId = SampleData.MacBookId,
        });
        AlertService.Create(new AlertInput { Name = "Aus", Role = SensorRole.CpuTemperature, Threshold = 50, DurationSeconds = 0, IsEnabled = false });
        AlertService.Create(new AlertInput { Name = "Laufwerk", SensorKey = "no/such/sensor", Kind = SensorKind.Temperature, Threshold = 50, DurationSeconds = 0 });
        var fired = 0;
        void OnFired(object? sender, AlertEvent alert) => fired++;
        AlertService.Fired += OnFired;
        try
        {
            Run(source, [95, 95, 95], from: 0);
        }
        finally
        {
            AlertService.Fired -= OnFired;
        }

        Assert.Equal(0, fired);
    }

    [Fact]
    public void An_alert_whose_sensor_gives_no_value_starts_over_and_never_fires_on_a_stale_value()
    {
        var source = new ScriptedSource();
        SensorHub.UseSourceForTests(source);
        var rule = AlertService.Create(new AlertInput
        {
            Name = "CPU zu heiß", Role = SensorRole.CpuTemperature, Comparison = AlertComparison.Above, Threshold = 90, DurationSeconds = 10, CooldownMinutes = 0,
        });
        var fired = new List<AlertEvent>();
        void OnFired(object? sender, AlertEvent alert) => fired.Add(alert);
        AlertService.Fired += OnFired;
        try
        {
            // hot for 8 s, then the sensor gives no value for 5 s: the value of before must not count on
            Run(source, Enumerable.Repeat(95d, 8).ToList(), from: 0);
            RunWithoutValue(source, ticks: 5, from: 8);
            Assert.Empty(fired);

            // hot again: the 10 s start anew
            Run(source, Enumerable.Repeat(95d, 10).ToList(), from: 13);
            Assert.Empty(fired);
            Run(source, [95], from: 23);
            Assert.Single(fired);
            Assert.Contains(rule.Id, AlertService.ActiveRules());

            // the sensor goes away while the rule is fired: it is not "ausgelöst" any more
            RunWithoutValue(source, ticks: 1, from: 24);
            Assert.DoesNotContain(rule.Id, AlertService.ActiveRules());
        }
        finally
        {
            AlertService.Fired -= OnFired;
        }
    }

    [Fact]
    public void An_alert_that_cannot_start_its_log_still_notifies_and_the_next_alerts_too()
    {
        // the log folder lies below a file: it can never be made
        var blocker = Path.Combine(_data.Folder, "kein-ordner");
        File.WriteAllText(blocker, "");
        SettingsService.Update(settings => settings with { Logging = settings.Logging with { Folder = Path.Combine(blocker, "Protokolle") } });
        var source = new ScriptedSource();
        SensorHub.UseSourceForTests(source);
        AlertService.Create(new AlertInput { Name = "A heiß", Role = SensorRole.CpuTemperature, Threshold = 90, DurationSeconds = 0, StartLog = true });
        AlertService.Create(new AlertInput { Name = "B heiß", Role = SensorRole.CpuTemperature, Threshold = 80, DurationSeconds = 0 });
        var fired = new List<string>();
        void OnFired(object? sender, AlertEvent alert) => fired.Add(alert.Rule.Name);
        AlertService.Fired += OnFired;
        try
        {
            Run(source, [95], from: 0);
        }
        finally
        {
            AlertService.Fired -= OnFired;
        }

        Assert.Equal(["A heiß", "B heiß"], fired.Order());
        Assert.False(LogService.IsRunning);
        Assert.Equal("LogFolder", Assert.Throws<BusinessException>(() => LogService.Start()).Field);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------

    /// <summary>Ticks one second apart in which the source gives no CPU temperature.</summary>
    private static void RunWithoutValue(ScriptedSource source, int ticks, int from)
    {
        for (var index = 0; index < ticks; index++)
        {
            source.Values.Enqueue(new() { ["cpu/load"] = 10 });
            AppClock.Pin(Start.AddSeconds(from + index));
            SensorHub.PollOnceForTests();
        }
    }

    private static void Tick(int count, int from = 0)
    {
        for (var tick = from; tick < from + count; tick++)
        {
            AppClock.Pin(Start.AddSeconds(tick));
            SensorHub.PollOnceForTests();
        }
    }

    /// <summary>One tick per second from <paramref name="from"/> with these CPU temperatures.</summary>
    private static void Run(ScriptedSource source, IReadOnlyList<double> temperatures, int from)
    {
        for (var index = 0; index < temperatures.Count; index++)
        {
            source.Values.Enqueue(new() { ["cpu/temp"] = temperatures[index] });
            AppClock.Pin(Start.AddSeconds(from + index));
            SensorHub.PollOnceForTests();
        }
    }

    private static void AssertPlausible(SensorInfo sensor, double value)
    {
        Assert.True(double.IsFinite(value), sensor.Key);
        var (minimum, maximum) = sensor.Kind switch
        {
            SensorKind.Temperature => (15d, 110d),
            SensorKind.Load or SensorKind.Control or SensorKind.Level => (0, 100),
            SensorKind.Clock => (100, 12_000),
            SensorKind.Power => (0, 400),
            SensorKind.Voltage => (0.5, 14),
            SensorKind.Fan => (0, 5000),
            SensorKind.Data => (0, 100),
            SensorKind.SmallData => (0, 16_384),
            SensorKind.Throughput => (0, 3.5e9),
            _ => (0, 1000),
        };
        Assert.True(value >= minimum && value <= maximum, $"{sensor.Key} = {value} is outside {minimum} … {maximum}");
    }

    /// <summary>A source whose second poll hangs until the test releases it (a driver call that does not return).</summary>
    private sealed class HangingSource : ISensorSource
    {
        private int _polls;
        private volatile bool _isPolling;

        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public bool IsDisposed { get; private set; }

        public bool WasDisposedWhilePolling { get; private set; }

        public SourceStatus Status { get; } = new("Test", SourceState.Full, "Testquelle");

        public SensorCatalog Discover() =>
            new([new HardwareInfo("cpu", "CPU", HardwareKind.Cpu)], [new SensorInfo("cpu/temp", "cpu", "CPU-Paket", SensorKind.Temperature)], 1);

        public bool Poll(IDictionary<string, double> values)
        {
            values["cpu/temp"] = 50;
            if (++_polls < 2)
            {
                return true;
            }

            _isPolling = true;
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(20));
            _isPolling = false;
            return true;
        }

        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            WasDisposedWhilePolling = _isPolling;
        }
    }

    /// <summary>A source whose sensors and values the test sets: values per poll from a queue, a hardware change, failures.</summary>
    private sealed class ScriptedSource : ISensorSource
    {
        public List<SensorInfo> Sensors { get; } =
        [
            new("cpu/temp", "cpu", "CPU-Paket", SensorKind.Temperature, SensorRole.CpuTemperature),
            new("cpu/load", "cpu", "CPU gesamt", SensorKind.Load, SensorRole.CpuLoad, 1),
        ];

        public Queue<Dictionary<string, double>> Values { get; } = new();

        public bool ChangeOnNextPoll { get; set; }

        public int ThrowOnPoll { get; set; }

        public int DiscoverCount { get; private set; }

        public int PollCount { get; private set; }

        /// <summary>The status until the first discovery (a platform source starts with "Wird gestartet …").</summary>
        public SourceStatus? StatusBeforeDiscovery { get; init; }

        public SourceStatus Status => DiscoverCount == 0 && StatusBeforeDiscovery is { } before ? before : new("Test", SourceState.Full, "Testquelle");

        public SensorCatalog Discover()
        {
            DiscoverCount++;
            var hardware = Sensors.Select(sensor => sensor.HardwareKey).Distinct().Select(key => new HardwareInfo(key, key.ToUpperInvariant(), HardwareKind.Cpu)).ToList();
            return new SensorCatalog(hardware, Sensors.ToList(), DiscoverCount);
        }

        public bool Poll(IDictionary<string, double> values)
        {
            PollCount++;
            if (ThrowOnPoll > 0)
            {
                ThrowOnPoll--;
                throw new IOException("Sensor gone");
            }

            if (ChangeOnNextPoll)
            {
                ChangeOnNextPoll = false;
                Values.Dequeue();
                return false;
            }

            if (Values.Count > 0)
            {
                foreach (var (key, value) in Values.Dequeue())
                {
                    values[key] = value;
                }
            }

            return true;
        }

        public void Dispose()
        {
        }
    }
}
