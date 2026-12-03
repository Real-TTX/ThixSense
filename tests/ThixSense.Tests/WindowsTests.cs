using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using ThixSense.Core.Sensors.Windows;
using ThixSense.Core.Sensors.Windows.Native;
using ThixSense.Core.SystemInfo.Windows;

namespace ThixSense.Tests;

/// <summary>
/// The Windows sensors without real sensors and without installing anything: the mapping of LibreHardwareMonitor's types, names and roles (pure),
/// the pipe protocol and a pipe end to end inside this process (a server with a scripted state, never the service), the composite source with
/// a scripted local reader, the elevated job's checks, the sc.exe command lines and the install steps (ProcessRunner.ForTests and a recording
/// machine), the PawnIO download check with local fake files, the status of the service from scripted facts, and the parsers of the summary.
/// Tests that need Windows' APIs return early elsewhere.
/// </summary>
public sealed class WindowsTests : IDisposable
{
    private const string Cpu = "/amdcpu/0";
    private const string Gpu = "/gpu-amd/0";
    private const string Nic1 = "/nic/%7BF14E2ADD-B258-4CDC-A0A9-11AF993F8932%7D";
    private const string Nic2 = "/nic/%7B68E81B52-0794-4D37-92C0-236C86FC7A0C%7D";

    private readonly TestData _data = new();
    private readonly List<(string File, IReadOnlyList<string> Arguments)> _programs = [];
    private Func<string, IReadOnlyList<string>, int> _exitCodes = (_, _) => 0;

    public WindowsTests()
    {
        ProcessRunner.ForTests = (file, arguments) =>
        {
            _programs.Add((file, arguments.ToList()));
            return new ProcessResult(_exitCodes(file, arguments), "", "");
        };
    }

    public void Dispose()
    {
        SensorServiceManager.MachineForTests = null;
        SensorServiceManager.FactsForTests = null;
        SensorServiceManager.PawnIoReleaseForTests = null;
        ElevationService.LauncherForTests = null;
        ElevationService.IsElevatedForTests = null;
        if (OperatingSystem.IsWindows())
        {
            WindowsSensors.TakeServiceCheckRequest();
        }

        _data.Dispose();
    }

    // ---- Mapping (pure) ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Lhm_types_and_names_map_to_the_kinds_of_ThixSense()
    {
        Assert.Equal(HardwareKind.Cpu, SensorMapping.HardwareKindOf("Cpu"));
        Assert.Equal(HardwareKind.Gpu, SensorMapping.HardwareKindOf("GpuNvidia"));
        Assert.Equal(HardwareKind.Gpu, SensorMapping.HardwareKindOf("GpuIntel"));
        Assert.Equal(HardwareKind.Motherboard, SensorMapping.HardwareKindOf("SuperIO"));
        Assert.Equal(HardwareKind.Motherboard, SensorMapping.HardwareKindOf("EmbeddedController"));
        Assert.Equal(HardwareKind.PowerSupply, SensorMapping.HardwareKindOf("Psu"));
        Assert.Equal(HardwareKind.PowerSupply, SensorMapping.HardwareKindOf("PowerMonitor"));
        Assert.Equal(HardwareKind.Storage, SensorMapping.HardwareKindOf("Storage"));
        Assert.Equal(HardwareKind.Controller, SensorMapping.HardwareKindOf("Something new"));

        Assert.Equal(SensorKind.Temperature, SensorMapping.SensorKindOf("Temperature"));
        Assert.Equal(SensorKind.SmallData, SensorMapping.SensorKindOf("SmallData"));
        Assert.Equal(SensorKind.Throughput, SensorMapping.SensorKindOf("Throughput"));
        Assert.Null(SensorMapping.SensorKindOf("Timing"));
        Assert.Null(SensorMapping.SensorKindOf("Conductivity"));

        Assert.Equal("CPU gesamt", SensorMapping.GermanName("CPU Total"));
        Assert.Equal("Kerne (Durchschnitt)", SensorMapping.GermanName("Cores (Average)"));
        Assert.Equal("Temperatur #3", SensorMapping.GermanName("Temperature #3"));
        Assert.Equal("Arbeitsspeicher", SensorMapping.GermanName("Total Memory"));
        Assert.Equal("Core #3", SensorMapping.GermanName("Core #3"));

        Assert.Equal(Guid.Parse("68E81B52-0794-4D37-92C0-236C86FC7A0C"), SensorMapping.NetworkAdapterOf(Nic2));
        Assert.Null(SensorMapping.NetworkAdapterOf(Cpu));
        Assert.Equal(2, SensorMapping.DriveNumberOf("/ssd/2"));
        Assert.Null(SensorMapping.DriveNumberOf("/nvme/x"));
        Assert.Equal(4, SensorMapping.CoreNumberOf("E-Core #4"));
        Assert.True(SensorMapping.IsCoreClock(Sensor(Cpu, "clock", 3, "Core #1", "Clock")));
        Assert.False(SensorMapping.IsCoreClock(Sensor(Cpu, "clock", 4, "Core #1 (Effective)", "Clock")));

        var fps = Sensor(Gpu, "factor", 0, "Fullscreen FPS", "Factor");
        Assert.False(SensorMapping.IsValue(fps, -1));
        Assert.True(SensorMapping.IsValue(fps, 60));
        Assert.False(SensorMapping.IsValue(Sensor(Cpu, "load", 0, "CPU Total", "Load"), double.NaN));
    }

    [Fact]
    public void Without_rights_the_cpu_keeps_its_loads_and_what_windows_fills()
    {
        var temperature = Sensor(Cpu, "temperature", 2, "Core (Tctl/Tdie)", "Temperature");
        var vid = Sensor(Cpu, "voltage", 2, "Core #1 VID", "Voltage");
        var load = Sensor(Cpu, "load", 0, "CPU Total", "Load");
        var power = Sensor(Cpu, "power", 0, "Package", "Power");

        Assert.False(SensorMapping.ShowSensor("Cpu", temperature, hasValue: true, limited: true, filled: false));
        Assert.False(SensorMapping.ShowSensor("Cpu", vid, hasValue: true, limited: true, filled: false));
        Assert.True(SensorMapping.ShowSensor("Cpu", load, hasValue: true, limited: true, filled: false));
        Assert.True(SensorMapping.ShowSensor("Cpu", power, hasValue: true, limited: true, filled: true));
        Assert.False(SensorMapping.ShowSensor("Cpu", power, hasValue: true, limited: true, filled: false));

        // with rights everything that gives a value; elsewhere a sensor without value is hidden
        Assert.True(SensorMapping.ShowSensor("Cpu", temperature, hasValue: true, limited: false, filled: false));
        Assert.False(SensorMapping.ShowSensor("GpuAmd", Sensor(Gpu, "factor", 0, "Fullscreen FPS", "Factor"), hasValue: false, limited: true, filled: false));
    }

    [Fact]
    public void Roles_go_to_the_right_sensors_of_this_test_machine()
    {
        var raw = MiniPc();
        var mapped = SensorMapping.Build(raw, new RoleContext(0, Guid.Parse("68E81B52-0794-4D37-92C0-236C86FC7A0C")), 1);
        var catalog = mapped.Catalog;

        Assert.Null(catalog.FindRole(SensorRole.CpuTemperature));
        Assert.Equal($"{Cpu}/load/0", catalog.FindRole(SensorRole.CpuLoad)!.Key);
        Assert.Equal($"{Cpu}/power/0", catalog.FindRole(SensorRole.CpuPower)!.Key);
        Assert.Equal($"{Cpu}/clock/1", catalog.FindRole(SensorRole.CpuClock)!.Key);
        Assert.Equal($"{Gpu}/temperature/4", catalog.FindRole(SensorRole.GpuTemperature)!.Key);
        Assert.Equal($"{Gpu}/load/0", catalog.FindRole(SensorRole.GpuLoad)!.Key);
        Assert.Equal($"{Gpu}/power/0", catalog.FindRole(SensorRole.GpuPower)!.Key);
        // the integrated Radeon has no "GPU Memory" load: ThixSense computes it from used and total
        Assert.Equal($"{Gpu}/load/memory", catalog.FindRole(SensorRole.GpuMemoryLoad)!.Key);
        Assert.Equal("/ram/load/0", catalog.FindRole(SensorRole.MemoryLoad)!.Key);
        Assert.Equal("/ram/data/0", catalog.FindRole(SensorRole.MemoryUsed)!.Key);
        Assert.Equal("/nvme/0/temperature/0", catalog.FindRole(SensorRole.DriveTemperature)!.Key);
        Assert.Equal("/nvme/0/load/53", catalog.FindRole(SensorRole.DriveActivity)!.Key);
        Assert.Equal($"{Nic2}/throughput/8", catalog.FindRole(SensorRole.NetworkDownload)!.Key);
        Assert.Equal($"{Nic2}/throughput/7", catalog.FindRole(SensorRole.NetworkUpload)!.Key);
        Assert.Null(catalog.FindRole(SensorRole.FanSpeed));

        // at most one sensor per role; the processor first; German names; kinds; the order by kind
        Assert.All(catalog.Sensors.Where(sensor => sensor.Role != SensorRole.None).GroupBy(sensor => sensor.Role), group => Assert.Single(group));
        Assert.Equal(HardwareKind.Cpu, catalog.Hardware[0].Kind);
        Assert.Equal("Arbeitsspeicher", catalog.FindHardware("/ram")!.Name);
        Assert.Equal("CPU gesamt", catalog.Find($"{Cpu}/load/0")!.Name);
        Assert.Equal(SensorKind.Throughput, catalog.Find($"{Nic2}/throughput/8")!.Kind);
        Assert.True(catalog.Find("/nvme/0/temperature/0")!.Order < catalog.Find("/nvme/0/load/53")!.Order);

        // without a context: the first drive and the first adapter
        var plain = SensorMapping.Build(raw, RoleContext.None, 2).Catalog;
        Assert.Equal($"{Nic1}/throughput/8", plain.FindRole(SensorRole.NetworkDownload)!.Key);
    }

    [Fact]
    public void Roles_of_a_desktop_with_intel_nvidia_superio_and_a_power_supply()
    {
        const string intel = "/intelcpu/0";
        const string nvidia = "/gpu-nvidia/0";
        const string igpu = "/gpu-intel-integrated/pci_8086";
        const string superIo = "/lpc/nct6799d/0";
        var raw = new RawCatalog(
        [
            new RawHardware("/motherboard", "ROG STRIX Z790-E", "Motherboard"),
            new RawHardware(intel, "Intel Core i9-13900K", "Cpu"),
            new RawHardware(igpu, "Intel UHD Graphics 770", "GpuIntel"),
            new RawHardware(nvidia, "NVIDIA GeForce RTX 4090", "GpuNvidia"),
            new RawHardware(superIo, "Nuvoton NCT6799D", "SuperIO", "/motherboard"),
            new RawHardware("/psu/corsair/0", "Corsair HX1200i", "Psu"),
            new RawHardware("/battery/x_1", "UPS", "Battery"),
        ],
        [
            Sensor(intel, "temperature", 0, "Core Max", "Temperature"),
            Sensor(intel, "temperature", 1, "CPU Package", "Temperature"),
            Sensor(intel, "power", 0, "CPU Package", "Power"),
            Sensor(intel, "load", 0, "CPU Total", "Load"),
            Sensor(intel, "clock", 1, "P-Core #1", "Clock"),
            Sensor(intel, "clock", 2, "P-Core #2", "Clock"),
            Sensor(intel, "clock", 3, "E-Core #1", "Clock"),
            Sensor(igpu, "temperature", 0, "GPU Core", "Temperature"),
            Sensor(nvidia, "temperature", 0, "GPU Core", "Temperature"),
            Sensor(nvidia, "temperature", 2, "GPU Hot Spot", "Temperature"),
            Sensor(nvidia, "load", 0, "GPU Core", "Load"),
            Sensor(nvidia, "load", 3, "GPU Memory", "Load"),
            Sensor(nvidia, "power", 0, "GPU Package", "Power"),
            Sensor(nvidia, "fan", 0, "GPU Fan", "Fan"),
            Sensor(nvidia, "timing", 0, "Memory Latency", "Timing"),
            Sensor(superIo, "temperature", 0, "CPU Core", "Temperature"),
            Sensor(superIo, "temperature", 1, "Motherboard", "Temperature"),
            Sensor(superIo, "fan", 0, "Chassis Fan #1", "Fan"),
            Sensor(superIo, "fan", 1, "CPU Fan", "Fan"),
            Sensor("/psu/corsair/0", "power", 0, "+12V", "Power"),
            Sensor("/psu/corsair/0", "power", 3, "Total watts", "Power"),
            Sensor("/battery/x_1", "level", 0, "Charge Level", "Level"),
            Sensor("/battery/x_1", "power", 0, "Charge/Discharge Rate", "Power"),
        ], 1);

        var mapped = SensorMapping.Build(raw, RoleContext.None, 1);
        var catalog = mapped.Catalog;
        Assert.Equal($"{intel}/temperature/1", catalog.FindRole(SensorRole.CpuTemperature)!.Key);
        Assert.Equal($"{intel}/power/0", catalog.FindRole(SensorRole.CpuPower)!.Key);
        // Intel has no "Cores (Average)": ThixSense adds it under the CPU's key
        Assert.Equal($"{intel}/clock/average", catalog.FindRole(SensorRole.CpuClock)!.Key);
        Assert.Equal($"{nvidia}/temperature/0", catalog.FindRole(SensorRole.GpuTemperature)!.Key);
        Assert.Equal($"{nvidia}/load/3", catalog.FindRole(SensorRole.GpuMemoryLoad)!.Key);
        Assert.Equal($"{nvidia}/power/0", catalog.FindRole(SensorRole.GpuPower)!.Key);
        Assert.Equal($"{superIo}/fan/1", catalog.FindRole(SensorRole.FanSpeed)!.Key);
        Assert.Equal($"{superIo}/temperature/1", catalog.FindRole(SensorRole.MotherboardTemperature)!.Key);
        Assert.Equal("/psu/corsair/0/power/3", catalog.FindRole(SensorRole.SystemPower)!.Key);
        Assert.Equal("/battery/x_1/level/0", catalog.FindRole(SensorRole.BatteryCharge)!.Key);
        Assert.Equal("/battery/x_1/power/0", catalog.FindRole(SensorRole.BatteryPower)!.Key);
        Assert.Null(catalog.Find($"{nvidia}/timing/0"));

        // the SuperIO chip sits on the mainboard and follows it
        var board = catalog.Hardware.ToList().FindIndex(hardware => hardware.Key == "/motherboard");
        Assert.Equal(superIo, catalog.Hardware[board + 1].Key);
        Assert.Equal("/motherboard", catalog.FindHardware(superIo)!.ParentKey);
        Assert.Equal(HardwareKind.Gpu, catalog.Hardware[1].Kind);

        // the derived average of the cores that have a value
        var values = new Dictionary<string, double> { [$"{intel}/clock/1"] = 5000, [$"{intel}/clock/2"] = 5400, [$"{intel}/clock/3"] = double.NaN };
        SensorMapping.ApplyDerived(mapped.Derived, values);
        Assert.Equal(5200, values[$"{intel}/clock/average"]);
    }

    [Fact]
    public void Derived_gpu_memory_needs_both_inputs()
    {
        var mapped = SensorMapping.Build(MiniPc(), RoleContext.None, 1);
        var values = new Dictionary<string, double> { [$"{Gpu}/smalldata/0"] = 512, [$"{Gpu}/smalldata/2"] = 2048 };
        SensorMapping.ApplyDerived(mapped.Derived, values);
        Assert.Equal(25, values[$"{Gpu}/load/memory"]);

        var missing = new Dictionary<string, double> { [$"{Gpu}/smalldata/0"] = 512 };
        SensorMapping.ApplyDerived(mapped.Derived, missing);
        Assert.False(missing.ContainsKey($"{Gpu}/load/memory"));
    }

    [Fact]
    public void The_service_replaces_sensors_of_the_same_key_and_the_rest_stays()
    {
        var local = new RawCatalog([new RawHardware(Cpu, "Ryzen", "Cpu"), new RawHardware("/ram", "Total Memory", "Memory")],
            [Sensor(Cpu, "load", 0, "CPU Total", "Load"), Sensor(Cpu, "power", 0, "Package", "Power"), Sensor("/ram", "load", 0, "Memory", "Load")], 3);
        var service = new RawCatalog([new RawHardware(Cpu, "AMD Ryzen 9", "Cpu"), new RawHardware("/lpc/it8689e/0", "ITE IT8689E", "SuperIO", "/motherboard")],
            [Sensor(Cpu, "temperature", 2, "Core (Tctl/Tdie)", "Temperature"), Sensor(Cpu, "power", 0, "Package", "Power")], 9);

        var merged = RawCatalog.Merge(local, service, 42);
        Assert.Equal(42, merged.Version);
        Assert.Equal([Cpu, "/ram", "/lpc/it8689e/0"], merged.Hardware.Select(hardware => hardware.Key));
        Assert.Equal("AMD Ryzen 9", merged.Hardware[0].Name);
        Assert.Equal(4, merged.Sensors.Count);
        Assert.Single(merged.Sensors, sensor => sensor.Key == $"{Cpu}/power/0");
        Assert.Equal(local.Sensors, RawCatalog.Merge(local, null, 1).Sensors);
    }

    // ---- The pipe protocol -------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_pipe_protocol_round_trips_and_refuses_another_version()
    {
        var state = ServiceStateOf(MiniPc(), new Dictionary<string, double> { [$"{Cpu}/load/0"] = 12.5, [$"{Cpu}/power/0"] = double.NaN });

        var (hello, closeAfterHello) = SensorProtocol.Answer(SensorProtocol.HelloRequest("1.0.0"), state);
        Assert.False(closeAfterHello);
        var parsedHello = SensorProtocol.ParseHello(hello);
        Assert.Equal(("0.1.7-20261203", "2.2.0", true, true), (parsedHello.Version, parsedHello.PawnIoVersion, parsedHello.PawnIoLoaded, parsedHello.Elevated));

        var catalog = SensorProtocol.ParseCatalog(SensorProtocol.Answer(SensorProtocol.CatalogRequest(), state).Answer);
        Assert.Equal(state.Catalog.Version, catalog.Version);
        Assert.Equal(state.Catalog.Hardware, catalog.Hardware);
        Assert.Equal(state.Catalog.Sensors, catalog.Sensors);

        var (version, values) = SensorProtocol.ParseValues(SensorProtocol.Answer(SensorProtocol.PollRequest(), state).Answer);
        Assert.Equal(state.Catalog.Version, version);
        Assert.Equal(12.5, values[$"{Cpu}/load/0"]);
        Assert.False(values.ContainsKey($"{Cpu}/power/0"));

        // another protocol: an error and the end of the connection – the client sees a version mismatch
        var (error, close) = SensorProtocol.Answer(SensorProtocol.HelloRequest("1.0.0", protocol: 2), state);
        Assert.True(close);
        Assert.Contains("\"message\":\"protocol\"", error);
        Assert.True(Assert.Throws<SensorProtocolException>(() => SensorProtocol.ParseHello(error)).IsVersionMismatch);
        Assert.True(Assert.Throws<SensorProtocolException>(() => SensorProtocol.ParseHello(SensorProtocol.HelloAnswer(state.Hello, protocol: 2))).IsVersionMismatch);

        // malformed, too long, unknown, nothing
        Assert.True(SensorProtocol.Answer("{not json", state).Close);
        var tooLong = SensorProtocol.Answer(new string(' ', SensorProtocol.MaxRequestLength + 1), state);
        Assert.Equal((null, true), tooLong);
        var unknown = SensorProtocol.Answer("{\"v\":1,\"type\":\"setFan\",\"value\":100}", state);
        Assert.False(unknown.Close);
        Assert.Contains("unknown", unknown.Answer);
        Assert.Equal((null, true), SensorProtocol.Answer(null, state));
        Assert.False(Assert.Throws<SensorProtocolException>(() => SensorProtocol.ParseValues(unknown.Answer)).IsVersionMismatch);
    }

    [Fact]
    public async Task The_pipe_works_end_to_end_and_trusts_only_its_server()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = $"ThixSense.Sensors.Test.{Guid.NewGuid():N}";
        var state = ServiceStateOf(MiniPc(), new Dictionary<string, double> { [$"{Cpu}/load/0"] = 33, [$"{Gpu}/smalldata/0"] = 1024, [$"{Gpu}/smalldata/2"] = 2048 });
        using var stop = new CancellationTokenSource();
        var server = StartServer(pipeName, () => state, stop.Token);

        var connection = Connect(pipeName, Environment.ProcessId);
        Assert.Equal(ServiceAvailability.Connected, connection.Availability);
        using (var source = connection.Source!)
        {
            Assert.Equal(SourceState.Full, source.Status.State);
            var catalog = source.Discover();
            Assert.Equal($"{Cpu}/load/0", catalog.FindRole(SensorRole.CpuLoad)!.Key);
            var values = new Dictionary<string, double>();
            Assert.True(source.Poll(values));
            Assert.Equal(33, values[$"{Cpu}/load/0"]);
            Assert.Equal(50, values[$"{Gpu}/load/memory"]);

            // a second client at the same time
            using var second = Connect(pipeName, Environment.ProcessId).Source!;
            Assert.NotNull(second.Discover().FindRole(SensorRole.CpuLoad));

            // the service discovered again: the client says the catalog changed
            state = state with { Catalog = state.Catalog with { Version = state.Catalog.Version + 1 } };
            Assert.False(source.Poll(new Dictionary<string, double>()));
        }

        // a pipe whose server is not the expected process is never read
        Assert.Equal(ServiceAvailability.Untrusted, Connect(pipeName, Environment.ProcessId + 1).Availability);
        Assert.Equal(ServiceAvailability.NoAnswer, ServiceSensorSource.Connect($"{pipeName}.missing", Environment.ProcessId, TimeSpan.FromMilliseconds(200)).Availability);

        stop.Cancel();
        await server;
    }

    [Fact]
    public void The_pipe_lets_authenticated_users_read_and_denies_the_network()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var sddl = SensorPipeServer.CreateSecurity(null).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        Assert.Contains(";;;NU)", sddl);
        Assert.Contains("(D;;", sddl);
        Assert.Contains(";;;SY)", sddl);
        Assert.Contains(";;;BA)", sddl);
        Assert.Contains("(A;;0x12019b;;;AU)", sddl);
        Assert.DoesNotContain(";;;WD)", sddl);
    }

    [Fact]
    public async Task A_service_of_another_protocol_is_outdated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = $"ThixSense.Sensors.Test.{Guid.NewGuid():N}";
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var answer = Task.Run(async () =>
        {
            await pipe.WaitForConnectionAsync();
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            await reader.ReadLineAsync();
            await writer.WriteLineAsync("{\"v\":2,\"type\":\"error\",\"message\":\"protocol\"}");
        });

        var connection = Connect(pipeName, Environment.ProcessId);
        await answer;
        Assert.Equal(ServiceAvailability.Outdated, connection.Availability);
        Assert.Null(connection.Source);
    }

    // ---- The composite source ------------------------------------------------------------------------------------------------------

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task The_windows_source_reads_the_service_over_its_own_and_falls_back()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = $"ThixSense.Sensors.Test.{Guid.NewGuid():N}";
        var serviceCatalog = new RawCatalog([new RawHardware(Cpu, "AMD Ryzen 9 7940HX", "Cpu"), new RawHardware("/nvme/0", "INTEL SSDPEKNW512G8H", "Storage")],
            [Sensor(Cpu, "temperature", 2, "Core (Tctl/Tdie)", "Temperature"), Sensor(Cpu, "power", 0, "Package", "Power"), Sensor("/nvme/0", "load", 53, "Total Activity", "Load")], 5);
        var state = ServiceStateOf(serviceCatalog, new Dictionary<string, double>
        {
            [$"{Cpu}/temperature/2"] = 61, [$"{Cpu}/power/0"] = 42, ["/nvme/0/load/53"] = 99,
        });
        using var stop = new CancellationTokenSource();
        var server = StartServer(pipeName, () => state, stop.Token);

        var local = new ScriptedSource(MiniPc(), new Dictionary<string, double> { [$"{Cpu}/load/0"] = 20, [$"{Cpu}/power/0"] = 38, ["/nvme/0/load/53"] = 5 });
        long now = 0;
        var looks = 0;
        var connectTimeout = TimeSpan.FromSeconds(3);
        WindowsSensors.TakeServiceCheckRequest();
        using var source = new WindowsSensorSource(() => local, () =>
            {
                looks++;
                return ServiceSensorSource.Connect(pipeName, Environment.ProcessId, connectTimeout);
            },
            localPreferredKeys: () => new HashSet<string> { "/nvme/0/load/53" }, milliseconds: () => now);

        Assert.Equal(SourceState.Limited, source.Status.State);
        var catalog = source.Discover();
        Assert.Equal(ServiceAvailability.Connected, source.ServiceAvailability);
        Assert.Equal("Sensordienst", source.Status.SourceName);
        Assert.Equal($"{Cpu}/temperature/2", catalog.FindRole(SensorRole.CpuTemperature)!.Key);
        Assert.Equal("AMD Ryzen 9 7940HX", catalog.FindHardware(Cpu)!.Name);
        Assert.NotNull(catalog.Find($"{Cpu}/load/0"));

        var values = new Dictionary<string, double>();
        Assert.True(source.Poll(values));
        Assert.Equal(42, values[$"{Cpu}/power/0"]);
        Assert.Equal(61, values[$"{Cpu}/temperature/2"]);
        Assert.Equal(20, values[$"{Cpu}/load/0"]);
        Assert.Equal(5, values["/nvme/0/load/53"]);
        Assert.Same(catalog, source.Discover());

        // the service goes away: the next poll says "changed", then this process alone
        stop.Cancel();
        await server;
        connectTimeout = TimeSpan.FromMilliseconds(100);
        Assert.False(source.Poll(new Dictionary<string, double>()));
        Assert.Equal(ServiceAvailability.NoAnswer, source.ServiceAvailability);
        Assert.Equal("Lokal", source.Status.SourceName);
        var alone = source.Discover();
        Assert.Null(alone.FindRole(SensorRole.CpuTemperature));
        Assert.NotSame(catalog, alone);

        // looked for again only after a while (5 s after a break, else every 30 s) – or at once after an install
        Assert.Equal(1, looks);
        now += 1_000;
        source.Poll(new Dictionary<string, double>());
        Assert.Equal(1, looks);
        now += 5_000;
        source.Poll(new Dictionary<string, double>());
        Assert.Equal(2, looks);
        source.Poll(new Dictionary<string, double>());
        Assert.Equal(2, looks);
        WindowsSensors.CheckServiceSoon();
        source.Poll(new Dictionary<string, double>());
        Assert.Equal(3, looks);
    }

    [Fact]
    public void An_outdated_service_is_not_used_and_says_update()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WindowsSensors.TakeServiceCheckRequest();
        var looks = 0;
        long now = 0;
        using var source = new WindowsSensorSource(() => new ScriptedSource(MiniPc(), new Dictionary<string, double>()), () =>
        {
            looks++;
            return new ServiceConnection(ServiceAvailability.Outdated, Detail: "Protokoll 2");
        }, milliseconds: () => now);

        Assert.NotEmpty(source.Discover().Sensors);
        Assert.Equal(SourceState.Limited, source.Status.State);
        Assert.Contains("veraltet", source.Status.Message);
        Assert.Contains("Sensordienst aktualisieren", source.Status.Hint);

        now += 29_000;
        source.Poll(new Dictionary<string, double>());
        Assert.Equal(1, looks);
        now += 1_000;
        source.Poll(new Dictionary<string, double>());
        Assert.Equal(2, looks);
    }

    [Fact]
    public void Tests_never_get_the_real_platform_source()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.True(WindowsSensors.IsTestHost);
        Assert.IsType<NullSensorSource>(WindowsSensors.Create());
    }

    // ---- Elevation -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_elevated_job_is_checked_before_anything_runs()
    {
        var json = JsonSerializer.Serialize(new ElevatedJob(ElevatedJobKind.InstallSensorService), SenseStore.Json);
        Assert.Equal(ElevatedJobKind.InstallSensorService, ElevationService.ReadJob(json, ElevationService.HashOf(json)).Kind);
        Assert.Equal(64, ElevationService.HashOf(json).Length);

        Assert.Contains("verändert", Assert.Throws<BusinessException>(() => ElevationService.ReadJob(json, ElevationService.HashOf(json + " "))).Message);
        Assert.Contains("verändert", Assert.Throws<BusinessException>(() => ElevationService.ReadJob(json.Replace("InstallSensorService", "RemovePawnIo"), ElevationService.HashOf(json))).Message);

        string Refused(string text) => Assert.Throws<BusinessException>(() => ElevationService.ReadJob(text, ElevationService.HashOf(text))).Message;
        Assert.Contains("ungültig", Refused("{\"kind\":\"FormatDisk\",\"format\":1}"));
        Assert.Contains("gibt es nicht", Refused("{\"kind\":42,\"format\":1}"));
        Assert.Contains("Auftragsformat", Refused("{\"kind\":\"InstallSensorService\",\"format\":2}"));
        Assert.Contains("ungültig", Refused("[1,2]"));

        Assert.True(ElevationService.IsJobFilePath(Path.Combine(_data.Folder, "job.json")));
        Assert.False(ElevationService.IsJobFilePath("job.json"));
        Assert.False(ElevationService.IsJobFilePath(Path.Combine(_data.Folder, "job.txt")));
        Assert.False(ElevationService.IsJobFilePath(Path.Combine(_data.Folder, "..", "job.json")));
        Assert.Equal(2, ElevationService.RunHost("job.json", "00"));
    }

    [Fact]
    public void The_elevated_host_copies_its_own_program_never_a_path_from_the_job()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var machine = new FakeMachine { PawnIo = new Version(2, 2, 0) };
        SensorServiceManager.MachineForTests = machine;
        ElevationService.IsElevatedForTests = () => true;
        var json = "{\"kind\":\"InstallSensorService\",\"format\":1,\"sourceExecutable\":\"C:\\\\Users\\\\Public\\\\evil.exe\",\"serviceFolder\":\"C:\\\\Users\\\\Public\"}";
        var jobFile = Path.Combine(_data.Folder, "elevated-test.json");
        File.WriteAllText(jobFile, json);

        Assert.Equal(0, ElevationService.RunHost(jobFile, ElevationService.HashOf(json)));
        var result = JsonSerializer.Deserialize<ElevatedResult>(File.ReadAllText(Path.Combine(_data.Folder, "elevated-test.result.json")), SenseStore.Json)!;
        Assert.True(result.Success, result.Message);
        Assert.Contains($"copy {machine.OwnProgramPath} -> {SensorServiceManager.ServiceExecutable}", machine.Calls);
        Assert.DoesNotContain(machine.Calls.Concat(_programs.SelectMany(program => program.Arguments)), call => call.Contains("Public", StringComparison.Ordinal));

        // not elevated, or forbidden by policy: nothing runs, the result says why
        _programs.Clear();
        machine.Calls.Clear();
        ElevationService.IsElevatedForTests = () => false;
        Assert.Equal(1, ElevationService.RunHost(jobFile, ElevationService.HashOf(json)));
        Assert.Contains("Administratorrechte", File.ReadAllText(Path.Combine(_data.Folder, "elevated-test.result.json")));
        ElevationService.IsElevatedForTests = () => true;
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableSensorService");
        Assert.Equal(1, ElevationService.RunHost(jobFile, ElevationService.HashOf(json)));
        Assert.Contains("DisableSensorService", File.ReadAllText(Path.Combine(_data.Folder, "elevated-test.result.json")));
        Assert.Empty(_programs);
        Assert.Empty(machine.Calls);
    }

    [Fact]
    public async Task A_declined_prompt_is_cancelled_and_an_accepted_one_runs_the_job()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ElevationService.ForTests = null;
        ElevationService.LauncherForTests = (_, _) => throw new Win32Exception(ElevationService.DeclinedCode);
        var declined = await Assert.ThrowsAsync<BusinessException>(() => SensorServiceManager.InstallAsync(@"C:\ThixSense\ThixSense.exe"));
        Assert.StartsWith("Abgebrochen", declined.Message);

        // accepted: the elevated side runs (here in this process) with the job file and its hash from the command line
        var machine = new FakeMachine { PawnIo = new Version(2, 2, 0), IsPawnIoOurs = true, Service = ServiceRunState.Running };
        SensorServiceManager.MachineForTests = machine;
        IReadOnlyList<string>? arguments = null;
        ElevationService.LauncherForTests = (program, args) =>
        {
            arguments = args;
            ElevationService.IsElevatedForTests = () => true;
            return ElevationService.RunHost(args[1], args[2]);
        };
        var result = await SensorServiceManager.RemoveAsync(@"C:\ThixSense\ThixSense.exe");
        Assert.True(result.Success, result.Message);
        Assert.Contains("PawnIO bleibt", result.Message);
        Assert.Equal(ElevationService.HostArgument, arguments![0]);
        Assert.False(File.Exists(arguments[1]));
        Assert.Empty(Directory.GetFiles(AppPaths.TempDirectory));
        Assert.True(WindowsSensors.TakeServiceCheckRequest());
    }

    // ---- The install steps -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_service_is_created_with_these_sc_command_lines()
    {
        const string exe = @"C:\Program Files\ThixSense\Sensordienst\ThixSense.exe";
        Assert.Equal(["create", "ThixSense.Sensors", "binPath=", $"\"{exe}\" --sensor-service", "start=", "delayed-auto", "obj=", "LocalSystem",
            "DisplayName=", "ThixSense Sensordienst"], SensorServiceManager.CreateArguments(exe));
        Assert.Equal("config", SensorServiceManager.ConfigArguments(exe)[0]);
        Assert.Equal(SensorServiceManager.CreateArguments(exe).Skip(1), SensorServiceManager.ConfigArguments(exe).Skip(1));
        Assert.Equal(
        [
            "description ThixSense.Sensors Liest Temperaturen, Spannungen, Lüfter und SMART für ThixSense (nur lesend).",
            "failure ThixSense.Sensors reset= 86400 actions= restart/5000/restart/30000/restart/120000",
            "failureflag ThixSense.Sensors 1",
            "sidtype ThixSense.Sensors unrestricted",
        ], SensorServiceManager.SettingArguments().Select(arguments => string.Join(' ', arguments)));
        Assert.StartsWith("DOTNET_BUNDLE_EXTRACT_BASE_DIR=", SensorServiceManager.ServiceEnvironment()[0]);
        Assert.EndsWith(@"ThixSense\Sensordienst\.net", SensorServiceManager.ServiceEnvironment()[0]);
    }

    [Fact]
    public void Install_update_and_remove_run_their_steps_in_order()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var machine = new FakeMachine { PawnIo = new Version(2, 1, 0) };
        SensorServiceManager.MachineForTests = machine;
        var exe = SensorServiceManager.ServiceExecutable;

        var installed = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallSensorService));
        Assert.True(installed.Success, installed.Message);
        Assert.All(_programs, program => Assert.Equal(SensorServiceManager.ScProgram, program.File));
        Assert.Equal(["create", "description", "failure", "failureflag", "sidtype", "start"], _programs.Select(program => program.Arguments[0]));
        Assert.Equal(SensorServiceManager.CreateArguments(exe), _programs[0].Arguments);
        Assert.Equal(
        [
            $"mkdir {SensorServiceManager.ServiceFolder}", $"copy {machine.OwnProgramPath} -> {exe}",
            $"env ThixSense.Sensors {SensorServiceManager.ServiceEnvironment()[0]}",
        ], machine.Calls);

        // it existed already (1073): configured with the same options
        _programs.Clear();
        _exitCodes = (_, arguments) => arguments[0] == "create" ? 1073 : 0;
        Assert.True(SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallSensorService)).Success);
        Assert.Equal(["create", "config", "description", "failure", "failureflag", "sidtype", "start"], _programs.Select(program => program.Arguments[0]));

        // a failing sc.exe ends the job with its code
        _exitCodes = (_, arguments) => arguments[0] == "start" ? 5 : 0;
        var failed = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallSensorService));
        Assert.False(failed.Success);
        Assert.Contains("sc.exe: 5", failed.Message);
        _exitCodes = (_, _) => 0;

        // update: stop, wait, copy, config, start
        _programs.Clear();
        machine.Calls.Clear();
        machine.Service = ServiceRunState.Running;
        Assert.True(SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.UpdateSensorService)).Success);
        Assert.Equal(["stop", "config", "start"], _programs.Select(program => program.Arguments[0]));
        Assert.Equal(["wait", $"copy {machine.OwnProgramPath} -> {exe}"], machine.Calls.Take(2));

        // remove: stop, delete, the folder
        _programs.Clear();
        machine.Calls.Clear();
        machine.Service = ServiceRunState.Running;
        var removed = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.RemoveSensorService));
        Assert.True(removed.Success);
        Assert.Equal(["stop ThixSense.Sensors", "delete ThixSense.Sensors"], _programs.Select(program => string.Join(' ', program.Arguments)));
        Assert.Contains($"rmdir {SensorServiceManager.ServiceFolder}", machine.Calls);

        // a service folder a user could write: nothing is installed there
        _programs.Clear();
        machine.Calls.Clear();
        machine.AdminOnly = false;
        var refused = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallSensorService));
        Assert.False(refused.Success);
        Assert.DoesNotContain(machine.Calls, call => call.StartsWith("copy", StringComparison.Ordinal));
        Assert.Empty(_programs);

        // the real check of a folder's rights (read only): Program Files is the administrators', a user's folder is not
        Assert.True(WindowsServiceMachine.IsWritableOnlyByAdministrators(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.False(WindowsServiceMachine.IsWritableOnlyByAdministrators(_data.Folder));

        // the new program cannot replace the old one (an antivirus holds it): the old service starts again
        machine.AdminOnly = true;
        machine.CopyFails = true;
        machine.Service = ServiceRunState.Running;
        var kept = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.UpdateSensorService));
        Assert.False(kept.Success);
        Assert.Contains("läuft weiter", kept.Message);
        Assert.Equal(["stop", "start"], _programs.Select(program => program.Arguments[0]));
    }

    [Fact]
    public void PawnIo_is_downloaded_checked_and_only_then_run()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var setup = Path.Combine(SensorServiceManager.ServiceFolder, "PawnIO_setup.exe");
        var fake = Encoding.ASCII.GetBytes("not the PawnIO setup");
        var machine = new FakeMachine { Download = fake };
        SensorServiceManager.MachineForTests = machine;

        // the pinned release: a file of another size or hash is refused and never run – the service is installed anyway
        var result = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallSensorService));
        Assert.True(result.Success, result.Message);
        Assert.Contains("Prüfsumme", result.Message);
        Assert.DoesNotContain(_programs, program => program.File == setup);
        Assert.Contains($"delete {setup}", machine.Calls);
        Assert.False(machine.IsPawnIoOurs);
        using (var file = new MemoryStream(fake))
        {
            Assert.False(PawnIoRelease.Pinned.Matches(file));
        }

        var sameSize = new byte[PawnIoRelease.Pinned.Size];
        using (var file = new MemoryStream(sameSize))
        {
            Assert.False(PawnIoRelease.Pinned.Matches(file));
        }

        // a release whose hash fits: run silently, 3010 = installed, a restart needed; ThixSense's marker set; the setup deleted
        SensorServiceManager.PawnIoReleaseForTests = PawnIoRelease.Pinned with { Sha256 = Convert.ToHexStringLower(SHA256.HashData(fake)), Size = fake.Length };
        _programs.Clear();
        machine.Calls.Clear();
        _exitCodes = (file, _) => file == setup ? 3010 : 0;
        var installed = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallPawnIo));
        Assert.True(installed.Success, installed.Message);
        Assert.Contains("Neustart", installed.Message);
        Assert.Equal(["-install", "-silent"], Assert.Single(_programs, program => program.File == setup).Arguments);
        Assert.True(machine.IsPawnIoOurs);
        Assert.Equal(["mkdir", "download", "delete"], machine.Calls.Select(call => call.Split(' ')[0]).Where(word => word is "mkdir" or "download" or "delete").Distinct());

        // a failing setup
        _exitCodes = (file, _) => file == setup ? 1603 : 0;
        machine.IsPawnIoOurs = false;
        Assert.Contains("1603", SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallPawnIo)).Message);
        Assert.False(machine.IsPawnIoOurs);
        _exitCodes = (_, _) => 0;

        // an old PawnIO of another program is reported, not upgraded; a current one is left alone
        _programs.Clear();
        machine.Calls.Clear();
        machine.PawnIo = new Version(1, 9, 0);
        Assert.Contains("veraltet", SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallPawnIo)).Message);
        machine.PawnIo = new Version(2, 0, 1);
        Assert.True(SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.InstallPawnIo)).Success);
        Assert.DoesNotContain(machine.Calls, call => call.StartsWith("download", StringComparison.Ordinal));
        Assert.Empty(_programs);
    }

    [Fact]
    public void Only_a_pawnio_that_thixsense_installed_is_removed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var machine = new FakeMachine { PawnIo = new Version(2, 2, 0), UninstallString = "\"C:\\Program Files\\PawnIO\\uninstall.exe\" -uninstall" };
        SensorServiceManager.MachineForTests = machine;
        var refused = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.RemovePawnIo));
        Assert.False(refused.Success);
        Assert.Contains("nicht von ThixSense", refused.Message);
        Assert.Empty(_programs);

        machine.IsPawnIoOurs = true;
        machine.Service = ServiceRunState.Running;
        var removed = SensorServiceManager.RunElevated(new ElevatedJob(ElevatedJobKind.RemovePawnIo));
        Assert.True(removed.Success, removed.Message);
        Assert.False(machine.IsPawnIoOurs);
        Assert.Equal(["sc.exe stop", "uninstall.exe -uninstall -silent", "sc.exe start"],
            _programs.Select(program => $"{Path.GetFileName(program.File)} {string.Join(' ', program.Arguments.Where(argument => argument != "ThixSense.Sensors"))}"));

        Assert.Equal(@"C:\Program Files\PawnIO\uninstall.exe", SensorServiceManager.UninstallerOf("\"C:\\Program Files\\PawnIO\\uninstall.exe\" -uninstall"));
        Assert.Equal(@"C:\PawnIO\uninstall.exe", SensorServiceManager.UninstallerOf(@"C:\PawnIO\uninstall.exe -uninstall"));
        Assert.Null(SensorServiceManager.UninstallerOf(""));
    }

    // ---- The status -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_status_of_service_and_driver_in_words()
    {
        var hello = new ServiceHello(1, AppInfo.Version, "2.2.0", PawnIoLoaded: true, Elevated: true);
        var notInstalled = SensorServiceManager.Describe(new SensorServiceFacts(ServiceRunState.NotInstalled, null, null, null, null, false));
        Assert.Equal((SensorServiceState.NotInstalled, false, false), (notInstalled.Service, notInstalled.IsDriverInstalled, notInstalled.IsUpdateAvailable));
        Assert.Contains("nicht eingerichtet", notInstalled.Message);

        var stopped = SensorServiceManager.Describe(new SensorServiceFacts(ServiceRunState.Stopped, null, null, "0.1.3-20261101", new Version(2, 2, 0), true));
        Assert.Equal(SensorServiceState.Stopped, stopped.Service);
        Assert.Equal(("0.1.3-20261101", "2.2.0", true, true), (stopped.Version, stopped.DriverVersion, stopped.IsDriverRemovable, stopped.IsUpdateAvailable));

        var running = SensorServiceManager.Describe(new SensorServiceFacts(ServiceRunState.Running, ServiceAvailability.Connected, hello, AppInfo.Version, new Version(2, 2, 0), false));
        Assert.Equal((SensorServiceState.Running, true, true, false, false),
            (running.Service, running.IsDriverInstalled, running.IsDriverLoaded, running.IsDriverRemovable, running.IsUpdateAvailable));
        Assert.Contains("alle Sensoren", running.Message);

        var withoutDriver = SensorServiceManager.Describe(new SensorServiceFacts(ServiceRunState.Running, ServiceAvailability.Connected,
            hello with { PawnIoLoaded = false, PawnIoVersion = null }, AppInfo.Version, null, false));
        Assert.Contains("PawnIO fehlt", withoutDriver.Message);

        var outdated = SensorServiceManager.Describe(new SensorServiceFacts(ServiceRunState.Running, ServiceAvailability.Outdated, null, "0.0.9", null, false));
        Assert.Equal(SensorServiceState.Outdated, outdated.Service);
        Assert.Contains("aktualisieren", outdated.Message);

        var silent = SensorServiceManager.Describe(new SensorServiceFacts(ServiceRunState.Running, ServiceAvailability.NoAnswer, null, null, null, false));
        Assert.Equal(SensorServiceState.Running, silent.Service);
        Assert.Contains("antwortet", silent.Message);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(SensorServiceState.NotSupported, SensorServiceManager.GetStatus().Service);
            return;
        }

        SensorServiceManager.FactsForTests = () => new SensorServiceFacts(ServiceRunState.Running, ServiceAvailability.Outdated, null, null, null, false);
        Assert.Equal(SensorServiceState.Outdated, SensorServiceManager.GetStatus().Service);
        SensorServiceManager.FactsForTests = () => throw new InvalidOperationException("SCM kaputt");
        var unknown = SensorServiceManager.GetStatus();
        Assert.Equal(SensorServiceState.NotInstalled, unknown.Service);
        Assert.Contains("SCM kaputt", unknown.Message);
    }

    // ---- The parsers of the summary and the native readers (pure) ---------------------------------------------------------------------------------

    [Fact]
    public void The_summary_mapping_names_what_windows_gives()
    {
        Assert.Equal("DDR5", WindowsSummaryMapping.MemoryTypeName(34));
        Assert.Equal("DDR4", WindowsSummaryMapping.MemoryTypeName(0x1A));
        Assert.Equal("LPDDR5", WindowsSummaryMapping.MemoryTypeName(35));
        Assert.Null(WindowsSummaryMapping.MemoryTypeName(0));
        Assert.Equal("Windows 11 Pro", WindowsSummaryMapping.OsName("Windows 10 Pro", 26200));
        Assert.Equal("Windows 10 Pro", WindowsSummaryMapping.OsName("Windows 10 Pro", 19045));
        Assert.Equal("AMD", WindowsSummaryMapping.CpuVendor("AuthenticAMD", "AMD Ryzen 9 7940HX"));
        Assert.Equal("Intel", WindowsSummaryMapping.CpuVendor("GenuineIntel", "13th Gen Intel(R) Core(TM) i9-13900K"));
        Assert.Equal("AMD", WindowsSummaryMapping.GpuVendor("AMD Radeon(TM) 610M", "Advanced Micro Devices, Inc."));
        Assert.Equal("NVIDIA", WindowsSummaryMapping.GpuVendor("NVIDIA GeForce RTX 4080", null));
        Assert.Equal(new DateTimeOffset(2025, 9, 25, 0, 0, 0, TimeSpan.Zero), WindowsSummaryMapping.DriverDate("9-25-2025"));
        Assert.Null(WindowsSummaryMapping.DriverDate("gestern"));
        Assert.Equal(NetworkKind.WiFi, WindowsSummaryMapping.NetworkKindOf(71, 9, "Intel(R) Wi-Fi 6E AX211"));
        Assert.Equal(NetworkKind.Ethernet, WindowsSummaryMapping.NetworkKindOf(6, 14, "Intel(R) Ethernet Controller I226-V"));
        Assert.Equal(NetworkKind.Bluetooth, WindowsSummaryMapping.NetworkKindOf(6, 10, "Bluetooth Device (Personal Area Network)"));
        Assert.Equal(DriveKind.Nvme, WindowsSummaryMapping.DriveKindOf(17, false));
        Assert.Equal(DriveKind.Ssd, WindowsSummaryMapping.DriveKindOf(11, false));
        Assert.Equal(DriveKind.Hdd, WindowsSummaryMapping.DriveKindOf(11, true));
        Assert.Equal(DriveKind.Unknown, WindowsSummaryMapping.DriveKindOf(7, null));
        Assert.Null(WindowsSummaryMapping.Clean("To Be Filled By O.E.M."));
        Assert.Null(WindowsSummaryMapping.Clean("  Default string "));
        Assert.Equal("F1WSA", WindowsSummaryMapping.Clean(" F1WSA\0"));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void The_native_readers_parse_the_bytes_windows_answers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal("NVMe", PhysicalDrives.BusTypeName(17));
        Assert.Equal("SATA", PhysicalDrives.BusTypeName(11));

        // STORAGE_DEVICE_DESCRIPTOR
        var descriptor = new byte[80];
        BinaryPrimitives.WriteInt32LittleEndian(descriptor.AsSpan(16), 40);
        BinaryPrimitives.WriteInt32LittleEndian(descriptor.AsSpan(28), 17);
        Encoding.ASCII.GetBytes("INTEL SSDPEKNW512G8H ").CopyTo(descriptor, 40);
        Assert.Equal(("INTEL SSDPEKNW512G8H", 17), PhysicalDrives.ParseDescriptor(descriptor));

        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR
        var temperatures = new byte[40];
        BinaryPrimitives.WriteInt16LittleEndian(temperatures.AsSpan(8), 80);
        BinaryPrimitives.WriteInt16LittleEndian(temperatures.AsSpan(10), 77);
        BinaryPrimitives.WriteUInt16LittleEndian(temperatures.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(temperatures.AsSpan(26), 49);
        var parsed = PhysicalDrives.ParseTemperatures(temperatures);
        Assert.Equal(49d, Assert.Single(parsed.Current));
        Assert.Equal((77d, 80d), (parsed.Warning, parsed.Critical));

        // the NVMe health log
        var log = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), 322);
        log[3] = 100;
        log[5] = 13;
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(32), 2_097_152);
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(112), 145_192);
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(128), 12_646);
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(202), 330);
        var health = PhysicalDrives.ParseNvmeHealth(log);
        Assert.Equal((49d, 100, 13, 145_192UL, 12_646UL), (health.CompositeCelsius, health.AvailableSpare, health.PercentageUsed, health.PowerCycles, health.PowerOnHours));
        Assert.Equal(2_097_152 * 512_000d / (1024d * 1024 * 1024), health.DataReadGb);
        Assert.Equal(new double?[] { null, 57d, null, null, null, null, null, null }, health.SensorCelsius);

        // DISK_PERFORMANCE
        var performance = new byte[88];
        BinaryPrimitives.WriteInt64LittleEndian(performance, 1000);
        BinaryPrimitives.WriteInt64LittleEndian(performance.AsSpan(32), 7);
        BinaryPrimitives.WriteInt64LittleEndian(performance.AsSpan(56), 99);
        Assert.Equal(new DiskPerformance(1000, 0, 0, 0, 7, 99), PhysicalDrives.ParsePerformance(performance));

        // SERVICE_STATUS_PROCESS
        var status = new byte[36];
        BinaryPrimitives.WriteInt32LittleEndian(status.AsSpan(4), 4);
        BinaryPrimitives.WriteInt32LittleEndian(status.AsSpan(28), 4711);
        Assert.Equal(new ServiceQuery(ServiceRunState.Running, 4711), ServiceControl.Parse(status));

        // MIB_IF_ROW2
        var row = new byte[1352];
        var guid = Guid.Parse("68E81B52-0794-4D37-92C0-236C86FC7A0C");
        guid.TryWriteBytes(row.AsSpan(12));
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(8), 12);
        Encoding.Unicode.GetBytes("Ethernet 2").CopyTo(row, 28);
        Encoding.Unicode.GetBytes("Intel(R) Ethernet Controller I226-V").CopyTo(row, 542);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(1128), 6);
        row[1152] = 0x1;
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(1156), 1);
        BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(1200), 2_500_000_000);
        var adapter = NetworkInterfaces.ParseRow(row);
        Assert.Equal((guid, 12, "Ethernet 2", "Intel(R) Ethernet Controller I226-V", true, true, 2_500_000_000L),
            (adapter.Id, adapter.Index, adapter.Alias, adapter.Description, adapter.IsHardware, adapter.IsUp, adapter.ReceiveLinkSpeed));
        row[1152] = 0x3;
        Assert.False(NetworkInterfaces.ParseRow(row).IsHardware);

        // BATTERY_INFORMATION
        var battery = new byte[36];
        BinaryPrimitives.WriteUInt32LittleEndian(battery, 0x80000000);
        Encoding.ASCII.GetBytes("LIon").CopyTo(battery, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(battery.AsSpan(12), 57_000);
        BinaryPrimitives.WriteUInt32LittleEndian(battery.AsSpan(16), 51_300);
        BinaryPrimitives.WriteUInt32LittleEndian(battery.AsSpan(32), 123);
        var summary = WindowsDevices.ParseBatteryInformation(battery)!;
        Assert.Equal((57_000d, 51_300d, 123, "Li-Ion", 90d), (summary.DesignCapacityMwh, summary.FullChargeCapacityMwh, summary.Cycles, summary.Chemistry, summary.HealthPercent));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void The_processor_topology_pairs_cores_with_their_counters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var buffer = new List<byte>();
        void Core(ulong mask, int group, byte efficiency)
        {
            var entry = new byte[48];
            BinaryPrimitives.WriteInt32LittleEndian(entry, 0);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(4), entry.Length);
            entry[9] = efficiency;
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(30), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(32), mask);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(40), (ushort)group);
            buffer.AddRange(entry);
        }

        Core(0b0011, 0, 1);
        Core(0b1100, 0, 1);
        Core(0b1_0000, 0, 0);
        var cache = new byte[56];
        BinaryPrimitives.WriteInt32LittleEndian(cache, 2);
        BinaryPrimitives.WriteInt32LittleEndian(cache.AsSpan(4), cache.Length);
        cache[8] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(cache.AsSpan(12), 32 * 1024 * 1024);
        buffer.AddRange(cache);
        var package = new byte[48];
        BinaryPrimitives.WriteInt32LittleEndian(package, 3);
        BinaryPrimitives.WriteInt32LittleEndian(package.AsSpan(4), package.Length);
        buffer.AddRange(package);

        var topology = CpuTopology.Parse(buffer.ToArray());
        Assert.Equal((1, 3, 5, true, 2, 1, 32_768), (topology.Packages, topology.Cores.Count, topology.Threads, topology.IsHybrid, topology.PerformanceCores,
            topology.EfficiencyCores, topology.CacheKb(3)));
        Assert.Equal(["0,0", "0,2", "0,4"], topology.Cores.Select(core => core.CounterInstance));

        // LHM's core clocks (by index) take the counters of Windows' cores; power from the Energy Meter's instances
        var amd = new[]
        {
            Sensor(Cpu, "clock", 3, "Core #1", "Clock"), Sensor(Cpu, "clock", 4, "Core #1 (Effective)", "Clock"), Sensor(Cpu, "clock", 5, "Core #2", "Clock"),
            Sensor(Cpu, "clock", 7, "Core #3", "Clock"), Sensor(Cpu, "power", 0, "Package", "Power"), Sensor(Cpu, "power", 1, "Core #1 (SMU)", "Power"),
            Sensor(Cpu, "power", 2, "Core #2 (SMU)", "Power"), Sensor(Cpu, "power", 9, "Core #9 (SMU)", "Power"),
        };
        var clocks = CpuCounterReader.MapClocks(amd, topology.Cores);
        Assert.Equal("0,2", clocks[$"{Cpu}/clock/5"]);
        Assert.False(clocks.ContainsKey($"{Cpu}/clock/4"));
        Assert.Empty(CpuCounterReader.MapClocks(amd, topology.Cores.Take(2).ToList()));

        var power = CpuCounterReader.MapPower(amd, ["_Total", "RAPL_Package0_PKG", "RAPL_Package0_Core0_CORE", "RAPL_Package0_Core1_CORE"]);
        Assert.Equal("RAPL_Package0_PKG", power[$"{Cpu}/power/0"]);
        Assert.Equal("RAPL_Package0_Core1_CORE", power[$"{Cpu}/power/2"]);
        Assert.False(power.ContainsKey($"{Cpu}/power/9"));
        var intel = CpuCounterReader.MapPower(
            [Sensor("/intelcpu/0", "power", 0, "CPU Package", "Power"), Sensor("/intelcpu/0", "power", 1, "CPU Cores", "Power"), Sensor("/intelcpu/0", "power", 2, "CPU Graphics", "Power")],
            ["RAPL_Package0_PKG", "RAPL_Package0_PP0", "RAPL_Package0_PP1"]);
        Assert.Equal(["RAPL_Package0_PKG", "RAPL_Package0_PP0", "RAPL_Package0_PP1"], intel.Values);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------------------------------------

    private static RawSensor Sensor(string hardware, string type, int index, string name, string sensorType) =>
        new($"{hardware}/{type}/{index}", hardware, name, sensorType, index);

    /// <summary>This test machine as LibreHardwareMonitor sees it without rights (Ryzen 9 7940HX, Radeon 610M, one NVMe, two adapters).</summary>
    private static RawCatalog MiniPc() => new(
    [
        new RawHardware(Cpu, "AMD Ryzen 9 7940HX with Radeon Graphics", "Cpu"),
        new RawHardware(Gpu, "AMD Radeon(TM) 610M", "GpuAmd"),
        new RawHardware("/vram", "Virtual Memory", "Memory"),
        new RawHardware("/ram", "Total Memory", "Memory"),
        new RawHardware("/nvme/0", "INTEL SSDPEKNW512G8H", "Storage"),
        new RawHardware(Nic1, "Realtek Gaming 2.5GbE Family Controller", "Network"),
        new RawHardware(Nic2, "Intel(R) Ethernet Controller I226-V", "Network"),
    ],
    [
        Sensor(Cpu, "load", 0, "CPU Total", "Load"),
        Sensor(Cpu, "load", 1, "CPU Core Max", "Load"),
        Sensor(Cpu, "clock", 1, "Cores (Average)", "Clock"),
        Sensor(Cpu, "clock", 3, "Core #1", "Clock"),
        Sensor(Cpu, "power", 0, "Package", "Power"),
        Sensor(Gpu, "temperature", 4, "GPU VR SoC", "Temperature"),
        Sensor(Gpu, "load", 0, "GPU Core", "Load"),
        Sensor(Gpu, "power", 0, "GPU Core", "Power"),
        Sensor(Gpu, "smalldata", 0, "GPU Memory Used", "SmallData"),
        Sensor(Gpu, "smalldata", 2, "GPU Memory Total", "SmallData"),
        Sensor("/vram", "load", 1, "Memory", "Load"),
        Sensor("/ram", "load", 0, "Memory", "Load"),
        Sensor("/ram", "data", 0, "Memory Used", "Data"),
        Sensor("/nvme/0", "temperature", 0, "Composite Temperature", "Temperature"),
        Sensor("/nvme/0", "load", 53, "Total Activity", "Load"),
        Sensor(Nic1, "throughput", 7, "Upload Speed", "Throughput"),
        Sensor(Nic1, "throughput", 8, "Download Speed", "Throughput"),
        Sensor(Nic2, "throughput", 7, "Upload Speed", "Throughput"),
        Sensor(Nic2, "throughput", 8, "Download Speed", "Throughput"),
    ], 7);

    private static ServiceState ServiceStateOf(RawCatalog catalog, Dictionary<string, double> values) =>
        new(new ServiceHello(1, "0.1.7-20261203", "2.2.0", true, true), catalog, values, new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));

    [SupportedOSPlatform("windows")]
    private static Task StartServer(string pipeName, Func<ServiceState> state, CancellationToken cancellationToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User;
        return Task.Run(() => SensorPipeServer.RunAsync(pipeName, state, user, cancellationToken), CancellationToken.None);
    }

    /// <summary>Connects – the server task may need a moment to create its first instance.</summary>
    [SupportedOSPlatform("windows")]
    private static ServiceConnection Connect(string pipeName, int trustedProcessId) =>
        ServiceSensorSource.Connect(pipeName, trustedProcessId, TimeSpan.FromSeconds(3));

    /// <summary>A local reader with a fixed catalog and values.</summary>
    private sealed class ScriptedSource(RawCatalog catalog, Dictionary<string, double> values) : RawSensorSource
    {
        public override SourceStatus Status { get; } = new("Lokal", SourceState.Limited, "lokal", "Hinweis");

        public override RawCatalog DiscoverRaw() => catalog;

        public override bool PollRaw(IDictionary<string, double> polled)
        {
            foreach (var (key, value) in values)
            {
                polled[key] = value;
            }

            return true;
        }

        public override void Dispose()
        {
        }
    }

    /// <summary>The machine of the elevated side, recorded: nothing is copied, deleted, downloaded or written to the registry.</summary>
    private sealed class FakeMachine : ISensorServiceMachine
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Calls { get; } = [];

        public string OwnProgramPath => @"C:\Users\Anna\AppData\Local\Programs\ThixSense\ThixSense.exe";

        public ServiceRunState Service { get; set; } = ServiceRunState.NotInstalled;

        public Version? PawnIo { get; set; }

        public string? UninstallString { get; set; }

        public byte[] Download { get; set; } = [];

        public bool AdminOnly { get; set; } = true;

        public bool IsPawnIoOurs { get; set; }

        public bool CopyFails { get; set; }

        public void CopyOwnProgram(string target)
        {
            if (CopyFails)
            {
                throw new IOException("Die Datei wird von einem anderen Prozess verwendet.");
            }

            Calls.Add($"copy {OwnProgramPath} -> {target}");
        }

        public void CreateFolder(string folder) => Calls.Add($"mkdir {folder}");

        public bool IsAdminOnly(string folder) => AdminOnly;

        public void DeleteFolder(string folder) => Calls.Add($"rmdir {folder}");

        public void DeleteFile(string path)
        {
            Calls.Add($"delete {path}");
            _files.Remove(path);
        }

        public Stream OpenRead(string path) => new MemoryStream(_files[path]);

        void ISensorServiceMachine.Download(Uri url, string target)
        {
            Calls.Add($"download {url}");
            _files[target] = Download;
        }

        public void SetServiceEnvironment(string serviceName, IReadOnlyList<string> variables) => Calls.Add($"env {serviceName} {string.Join(';', variables)}");

        public ServiceQuery QueryService(string serviceName) => new(Service, Service == ServiceRunState.Running ? 4711 : 0);

        public bool WaitForServiceStopped(string serviceName, TimeSpan timeout)
        {
            Calls.Add("wait");
            Service = ServiceRunState.Stopped;
            return true;
        }

        public Version? PawnIoVersion() => PawnIo;

        public string? PawnIoUninstallString() => UninstallString;
    }
}
