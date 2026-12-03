using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Mac;
using ThixSense.Core.SystemInfo;
using ThixSense.Core.SystemInfo.Mac;
using Xunit.Abstractions;

namespace ThixSense.Tests;

/// <summary>
/// The macOS source and summary without a Mac: the pure parts run everywhere – SMC data types, the key tables, plausibility, the IOHID names,
/// IOReport energy and clocks, the macOS 27 guards, memory as Activity Monitor shows it, network and disk rates with wrapping counters (over at least
/// 100 ms, the baseline kept over a new discovery; a sleep seen on the clock that counts it), the battery
/// units, the GPU statistics, the catalog with its roles and the status, and system_profiler JSON of an M3 Pro MacBook Pro and an Intel iMac into the
/// system summary. One test runs only on macOS (CI's VM, the owner's Mac): the real source discovers and polls twice without throwing.
/// </summary>
public sealed class MacTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private readonly TestData _data = new();
    private readonly ITestOutputHelper _output;

    public MacTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _data.Dispose();

    // ---- SMC: the struct, FourCCs and data types --------------------------------------------------------------------------

    [Fact]
    public void The_smc_key_data_struct_has_the_kernels_layout()
    {
        Assert.Equal(80, Marshal.SizeOf<SmcKeyData>());
        Assert.Equal(80, Unsafe.SizeOf<SmcKeyData>());
        Assert.Equal(28, (int)Marshal.OffsetOf<SmcKeyData>(nameof(SmcKeyData.DataSize)));
        Assert.Equal(32, (int)Marshal.OffsetOf<SmcKeyData>(nameof(SmcKeyData.DataType)));
        Assert.Equal(40, (int)Marshal.OffsetOf<SmcKeyData>(nameof(SmcKeyData.Result)));
        Assert.Equal(42, (int)Marshal.OffsetOf<SmcKeyData>(nameof(SmcKeyData.Data8)));
        Assert.Equal(44, (int)Marshal.OffsetOf<SmcKeyData>(nameof(SmcKeyData.Data32)));
        Assert.Equal(48, (int)Marshal.OffsetOf<SmcKeyData>(nameof(SmcKeyData.Bytes)));
    }

    [Fact]
    public void Smc_keys_and_types_are_four_characters_packed_big_endian()
    {
        Assert.Equal(0x54433050u, SmcValue.ToFourCc("TC0P"));
        Assert.Equal("TC0P", SmcValue.FromFourCc(0x54433050));
        Assert.Equal("flt ", SmcValue.FromFourCc(0x666C7420));
        Assert.Equal("ui8 ", SmcValue.FromFourCc(SmcValue.ToFourCc("ui8 ")));
        Assert.Equal("?KEY", SmcValue.FromFourCc(0x014B4559));
        Assert.Throws<ArgumentException>(() => SmcValue.ToFourCc("TC0"));
    }

    [Theory]
    [InlineData("sp78", new byte[] { 0x2E, 0x80 }, 46.5)]                  // Intel temperatures: ÷ 256
    [InlineData("sp78", new byte[] { 0xFF, 0x00 }, -1)]                    // signed
    [InlineData("fpe2", new byte[] { 0x1F, 0x40 }, 2000)]                  // Intel fan RPM: ÷ 4
    [InlineData("fp88", new byte[] { 0x0C, 0x80 }, 12.5)]
    [InlineData("fp4c", new byte[] { 0x10, 0x00 }, 1)]
    [InlineData("sp1e", new byte[] { 0x20, 0x00 }, 0.5)]
    [InlineData("spf0", new byte[] { 0x01, 0x2C }, 300)]
    [InlineData("flt ", new byte[] { 0x00, 0x00, 0x35, 0x42 }, 45.25)]   // Apple Silicon: IEEE float, little-endian
    [InlineData("ioft", new byte[] { 0x00, 0x80, 0x01, 0, 0, 0, 0, 0 }, 1.5)] // Int64 little-endian ÷ 65536
    [InlineData("ui8 ", new byte[] { 2 }, 2)]
    [InlineData("si8 ", new byte[] { 0xFD }, -3)]
    [InlineData("ui16", new byte[] { 0x12, 0x34 }, 0x1234)]
    [InlineData("si16", new byte[] { 0xFF, 0xFE }, -2)]
    [InlineData("ui32", new byte[] { 0x00, 0x00, 0x05, 0xDC }, 1500)]     // #KEY
    [InlineData("si32", new byte[] { 0xFF, 0xFF, 0xFF, 0xF6 }, -10)]
    [InlineData("flag", new byte[] { 1 }, 1)]
    [InlineData("pwm ", new byte[] { 0x80, 0x00 }, 50)]
    public void Smc_values_decode_by_their_data_type(string dataType, byte[] bytes, double expected)
    {
        Assert.True(SmcValue.TryDecode(dataType, bytes, out var value));
        Assert.Equal(expected, value, 6);
    }

    [Fact]
    public void Smc_values_that_cannot_be_decoded_are_refused()
    {
        Assert.False(SmcValue.TryDecode("{fds", new byte[16], out _));   // a text type
        Assert.False(SmcValue.TryDecode("flt ", new byte[2], out _));    // too short
        Assert.False(SmcValue.TryDecode("ui32", new byte[3], out _));
        Assert.False(SmcValue.TryDecode("sp77", new byte[2], out _));    // 7 + 7 + sign ≠ 16 bits
        Assert.False(SmcValue.TryDecode("xyz?", new byte[4], out _));
        Assert.False(SmcValue.TryDecode("flt ", BitConverter.GetBytes(float.NaN), out _));

        var descriptor = new byte[16];
        "Left Side"u8.CopyTo(descriptor.AsSpan(4));
        Assert.Equal("Left Side", SmcValue.TryDecodeText("{fds", descriptor));
        Assert.Equal("ABC", SmcValue.TryDecodeText("ch8*", "ABC\0\0"u8));
        Assert.Null(SmcValue.TryDecodeText("ui8 ", new byte[] { 1 }));
    }

    // ---- SMC: the key tables, groups and plausibility ---------------------------------------------------------------------

    [Fact]
    public void Smc_keys_are_named_by_the_table_of_their_chip_generation()
    {
        Assert.Equal(("E-Kern 1", 'E'), Named(SmcKeyCatalog.Describe("Tp09", MacChipFamily.M1)));
        Assert.Equal(("P-Kern 3", 'P'), Named(SmcKeyCatalog.Describe("Tp09", MacChipFamily.M2))); // the same key, another core
        Assert.Equal(("P-Kern 1", 'P'), Named(SmcKeyCatalog.Describe("Tf04", MacChipFamily.M3)));
        Assert.Equal(("GPU 3", 'G'), Named(SmcKeyCatalog.Describe("Tg0K", MacChipFamily.M4)));
        Assert.Equal(("GPU 1", 'G'), Named(SmcKeyCatalog.Describe("Tg1U", MacChipFamily.M4))); // M4 Pro/Max
        Assert.Equal(SmcGroup.Memory, SmcKeyCatalog.Describe("Tm0p", MacChipFamily.M4)?.Group);
        Assert.Null(SmcKeyCatalog.Describe("Tm0p", MacChipFamily.M4)?.CoreKind);

        Assert.Equal(("CPU (Nähe)", null), Named(SmcKeyCatalog.Describe("TC0P", MacChipFamily.Intel)));
        Assert.Equal(("CPU-Kern 3", 'P'), Named(SmcKeyCatalog.Describe("TC2C", MacChipFamily.Intel)));
        Assert.Equal("CPU-Kern 1 (roh)", SmcKeyCatalog.Describe("TC0c", MacChipFamily.Intel)?.Name);
        Assert.Equal("SSD (NAND)", SmcKeyCatalog.Describe("TH0x", MacChipFamily.M2)?.Name);
        Assert.Equal("SSD", SmcKeyCatalog.Describe("TH0x", MacChipFamily.Intel)?.Name);

        var total = SmcKeyCatalog.Describe("PSTR", MacChipFamily.M3);
        Assert.Equal((true, SmcQuantity.Power, SmcGroup.PowerSupply), (total?.IsKnown, total?.Quantity, total?.Group));
        Assert.Equal(SmcGroup.Battery, SmcKeyCatalog.Describe("PPBR", MacChipFamily.Intel)?.Group);
    }

    [Fact]
    public void Unknown_smc_keys_get_a_generic_name_and_a_group_by_their_second_letter()
    {
        var m5 = SmcKeyCatalog.Describe("Tp0K", MacChipFamily.M5); // no table for M5: generic
        Assert.Equal(("SMC Tp0K", false, SmcGroup.Cpu, (char?)null), (m5?.Name, m5?.IsKnown, m5?.Group, m5?.CoreKind));
        Assert.Equal(SmcGroup.Gpu, SmcKeyCatalog.Describe("Tg9Z", MacChipFamily.Unknown)?.Group);
        Assert.Equal(SmcGroup.Battery, SmcKeyCatalog.Describe("TG0B", MacChipFamily.M1)?.Group);         // gas gauge on Apple Silicon
        Assert.Equal(SmcGroup.Gpu, SmcKeyCatalog.Describe("TG1D", MacChipFamily.Intel)?.Group);          // a GPU on Intel
        Assert.Equal(SmcGroup.Storage, SmcKeyCatalog.Describe("TS0P", MacChipFamily.M2)?.Group);
        Assert.Equal(SmcGroup.Ambient, SmcKeyCatalog.Describe("TaLT", MacChipFamily.M3)?.Group);
        Assert.Equal(SmcGroup.Mainboard, SmcKeyCatalog.Describe("TZ1C", MacChipFamily.M3)?.Group);
        Assert.Equal((SmcQuantity.Voltage, SmcGroup.Cpu), Quantity(SmcKeyCatalog.Describe("VC1C", MacChipFamily.M1)));
        Assert.Equal((SmcQuantity.Current, SmcGroup.PowerSupply), Quantity(SmcKeyCatalog.Describe("IR1R", MacChipFamily.M1)));
        Assert.Equal((SmcQuantity.Power, SmcGroup.Memory), Quantity(SmcKeyCatalog.Describe("PM9R", MacChipFamily.M1)));

        // not sensors: fans (separately), the key count, battery data, the calibration constant
        Assert.Null(SmcKeyCatalog.Describe("F0Ac", MacChipFamily.M1));
        Assert.Null(SmcKeyCatalog.Describe("#KEY", MacChipFamily.M1));
        Assert.Null(SmcKeyCatalog.Describe("B0AV", MacChipFamily.Intel));
        Assert.Null(SmcKeyCatalog.Describe("TR0Z", MacChipFamily.M1));
        Assert.Equal(("F1Ac", "F1Mn", "F1Mx", "F1Tg", "F1ID"), SmcKeyCatalog.FanKeys(1));
    }

    [Fact]
    public void Only_plausible_smc_values_are_kept()
    {
        Assert.False(SmcKeyCatalog.IsPlausible(SmcQuantity.Temperature, 0));     // no sensor
        Assert.False(SmcKeyCatalog.IsPlausible(SmcQuantity.Temperature, -127));  // an empty probe on Apple Silicon
        Assert.False(SmcKeyCatalog.IsPlausible(SmcQuantity.Temperature, 130));
        Assert.True(SmcKeyCatalog.IsPlausible(SmcQuantity.Temperature, 45.2));
        Assert.True(SmcKeyCatalog.IsPlausible(SmcQuantity.Power, 0));
        Assert.False(SmcKeyCatalog.IsPlausible(SmcQuantity.Power, 2500));
        Assert.False(SmcKeyCatalog.IsPlausible(SmcQuantity.Voltage, -0.1));
        Assert.False(SmcKeyCatalog.IsPlausible(SmcQuantity.Current, double.NaN));

        var knownPower = SmcKeyCatalog.Describe("PPBR", MacChipFamily.M1)!;    // 0 W on mains power: kept
        var unknownPower = SmcKeyCatalog.Describe("PX9R", MacChipFamily.M1)!;  // an unpopulated rail reads 0: dropped
        var unknownTemperature = SmcKeyCatalog.Describe("TX9z", MacChipFamily.M1)!;
        Assert.True(SmcKeyCatalog.IsKeptAtDiscovery(knownPower, 0));
        Assert.False(SmcKeyCatalog.IsKeptAtDiscovery(unknownPower, 0));
        Assert.True(SmcKeyCatalog.IsKeptAtDiscovery(unknownPower, 1.5));
        Assert.True(SmcKeyCatalog.IsKeptAtDiscovery(unknownTemperature, 38));
        Assert.False(SmcKeyCatalog.IsKeptAtDiscovery(unknownTemperature, 0));
        Assert.False(SmcKeyCatalog.IsKeptAtDiscovery(knownPower, null));
    }

    [Fact]
    public void The_chip_generation_comes_from_the_brand_string()
    {
        Assert.Equal((MacChipFamily.M3, MacChipTier.Max), MacPlatform.ParseChip("Apple M3 Max", true));
        Assert.Equal((MacChipFamily.M1, MacChipTier.Base), MacPlatform.ParseChip("Apple M1", true));
        Assert.Equal((MacChipFamily.M4, MacChipTier.Pro), MacPlatform.ParseChip("Apple M4 Pro", true));
        Assert.Equal((MacChipFamily.M2, MacChipTier.Ultra), MacPlatform.ParseChip("Apple M2 Ultra", true));
        Assert.Equal(MacChipFamily.M2, MacPlatform.ParseChip("Apple M2 (Virtual)", true).Family);
        Assert.Equal(MacChipFamily.Intel, MacPlatform.ParseChip("Intel(R) Core(TM) i7-9750H CPU @ 2.60GHz", false).Family);
        Assert.Equal(MacChipFamily.Unknown, MacPlatform.ParseChip("VirtualApple @ 2.50GHz processor", true).Family); // Rosetta
        Assert.Equal(MacChipFamily.Unknown, MacPlatform.ParseChip("Apple M9", true).Family);
        Assert.Equal(27, (MacPlatform.Unknown with { OsVersion = "27.1" }).OsMajorVersion);
        Assert.Equal(0, MacPlatform.Unknown.OsMajorVersion);
    }

    // ---- IOHID ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Hid_sensors_are_grouped_by_their_names()
    {
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("pACC MTR Temp Sensor2"));
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("eACC MTR Temp Sensor0"));
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("PMU tdie1"));
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("PMU2 tdie3"));
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("SOC MTR Temp Sensor1"));
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("PMGR SOC Die Temp Sensor0"));
        Assert.Equal(SmcGroup.Cpu, HidSensorNames.GroupOf("ANE MTR Temp Sensor1"));
        Assert.Equal(SmcGroup.Gpu, HidSensorNames.GroupOf("GPU MTR Temp Sensor1"));
        Assert.Equal(SmcGroup.Storage, HidSensorNames.GroupOf("NAND CH0 temp"));
        Assert.Equal(SmcGroup.Battery, HidSensorNames.GroupOf("gas gauge battery"));
        Assert.Equal(SmcGroup.Mainboard, HidSensorNames.GroupOf("PMU tdev1"));
        Assert.Equal(SmcGroup.Mainboard, HidSensorNames.GroupOf("PMU TP3w"));

        Assert.Equal('P', HidSensorNames.ClusterOf("pACC MTR Temp Sensor2"));
        Assert.Equal('E', HidSensorNames.ClusterOf("eACC MTR Temp Sensor0"));
        Assert.Null(HidSensorNames.ClusterOf("PMU tdie1"));
        Assert.True(HidSensorNames.IsIgnored("PMU tcal"));
        Assert.False(HidSensorNames.IsIgnored("PMU tdie1"));
        Assert.Equal("PMU tdie1", HidSensorNames.Unique("PMU tdie1", 1));
        Assert.Equal("PMU tdie1 #2", HidSensorNames.Unique("PMU tdie1", 2));
    }

    [Fact]
    public void A_raw_tdev_value_is_divided_by_256_and_implausible_values_are_dropped()
    {
        Near(45, HidSensorNames.Normalize("PMU tdev1", 45 * 256));
        Near(51.5, HidSensorNames.Normalize("PMU tdie3", 51.5));
        Assert.Null(HidSensorNames.Normalize("PMU tdie3", 200));  // only tdev reports sp78
        Assert.Null(HidSensorNames.Normalize("NAND CH0 temp", 0));
        Assert.Null(HidSensorNames.Normalize("NAND CH0 temp", -40));
        Assert.Null(HidSensorNames.Normalize("GPU MTR Temp Sensor1", double.NaN));
    }

    // ---- IOReport: energy, clocks, the macOS 27 guards --------------------------------------------------------------------

    [Theory]
    [InlineData(1500L, "mJ", 1.5, 1.0)]
    [InlineData(2_000_000L, "uJ", 1.0, 2.0)]
    [InlineData(2_000_000L, "µJ", 1.0, 2.0)]
    [InlineData(2_000_000_000L, "nJ", 1.0, 2.0)]
    [InlineData(500L, " mJ ", 0.25, 2.0)] // unit labels may carry spaces
    public void Ioreport_energy_becomes_watts_per_unit(long energy, string unit, double seconds, double watts) =>
        Near(watts, MacSensorMath.EnergyToWatts(energy, unit, seconds));

    [Fact]
    public void Ioreport_energy_without_a_known_unit_or_with_a_reset_gives_no_watts()
    {
        Assert.Null(MacSensorMath.EnergyToWatts(-1, "mJ", 1));   // the invalid sentinel or a reset
        Assert.Null(MacSensorMath.EnergyToWatts(100, "J", 1));
        Assert.Null(MacSensorMath.EnergyToWatts(100, "mJ", 0));
    }

    [Fact]
    public void The_clock_is_the_residency_weighted_mean_of_the_active_states()
    {
        var clock = MacSensorMath.AverageFrequency([("IDLE", 50), ("V0P5", 25), ("V1P4", 25)], [600, 1200]);
        Near(900, clock?.FrequencyMhz);
        Near(0.5, clock?.ActiveRatio);

        var withDown = MacSensorMath.AverageFrequency([("DOWN", 10), ("IDLE", 10), ("V0", 0), ("V1", 20)], [1000, 3000]);
        Near(3000, withDown?.FrequencyMhz);
        Near(0.5, withDown?.ActiveRatio);

        var idle = MacSensorMath.AverageFrequency([("IDLE", 100), ("V0", 0), ("V1", 0)], [702, 3504]);
        Near(702, idle?.FrequencyMhz); // idle the whole interval: the lowest clock
        Near(0, idle?.ActiveRatio);

        Assert.Null(MacSensorMath.AverageFrequency([("IDLE", 1), ("A", 1)], [1, 2, 3])); // the table of another cluster: no index out of range
        Assert.Null(MacSensorMath.AverageFrequency([("IDLE", 1), ("A", 1)], []));
    }

    [Fact]
    public void Dvfs_tables_are_read_in_hz_or_khz_by_their_magnitude()
    {
        Assert.Equal([600, 3228], MacSensorMath.ParseDvfsTable(DvfsTable(600_000_000, 3_228_000_000)));  // M1–M3: Hz
        Assert.Equal([1020, 4512], MacSensorMath.ParseDvfsTable(DvfsTable(1_020_000, 4_512_000)));       // M4 CPU: kHz
        Assert.Equal([0, 389, 1296], MacSensorMath.ParseDvfsTable(DvfsTable(0, 389_000_000, 1_296_000_000))); // GPU with its OFF entry
        Assert.Equal([800, 1200], MacSensorMath.ParseDvfsTable(DvfsTable(800, 1200)));                   // already MHz
        Assert.Empty(MacSensorMath.ParseDvfsTable([1, 2, 3]));

        Assert.Equal(("voltage-states22-sram", "voltage-states5-sram"),
            MacSensorMath.ParseAccClusters([1, 0, 0, 0, 0, 0, 0, 0, 5, 2, 0, 0, 0, 0, 0, 0, 22, 1, 0, 0, 0, 0, 0, 0]));
        Assert.Null(MacSensorMath.ParseAccClusters([1, 0, 0, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void The_dvfs_tables_come_from_the_sram_keys_or_from_acc_clusters()
    {
        var m1 = new Dictionary<string, byte[]>
        {
            ["voltage-states1-sram"] = DvfsTable(600_000_000, 2_064_000_000),
            ["voltage-states5-sram"] = DvfsTable(600_000_000, 3_228_000_000),
            ["voltage-states9"] = DvfsTable(0, 389_000_000, 1_278_000_000),
            ["voltage-states1"] = DvfsTable(0, 0), // the keys without -sram hold zeros
        };
        var tables = SocFrequencyTables.FromProperties(key => m1.GetValueOrDefault(key));
        Assert.NotNull(tables);
        Assert.Equal([600, 2064], tables.EfficiencyMhz);
        Assert.Equal([600, 3228], tables.PerformanceMhz);
        Assert.Equal([0, 389, 1278], tables.GpuMhz);

        var m5 = new Dictionary<string, byte[]>
        {
            ["acc-clusters"] = [5, 2, 0, 0, 0, 0, 0, 0, 22, 1, 0, 0, 0, 0, 0, 0],
            ["voltage-states22-sram"] = DvfsTable(1_200_000, 4_000_000),
            ["voltage-states5-sram"] = DvfsTable(1_400_000, 4_600_000),
        };
        var newer = SocFrequencyTables.FromProperties(key => m5.GetValueOrDefault(key));
        Assert.NotNull(newer);
        Assert.Equal([1200, 4000], newer.EfficiencyMhz); // the second tier stands in
        Assert.Equal([1400, 4600], newer.PerformanceMhz);
        Assert.Empty(newer.GpuMhz);

        Assert.Null(SocFrequencyTables.FromProperties(_ => null)); // Intel, VM: no pmgr tables
    }

    [Fact]
    public void An_ioreport_interval_gives_the_power_and_the_cluster_and_gpu_clocks()
    {
        var tables = new SocFrequencyTables([600, 972, 1332, 1704, 2064], [660, 924, 1188, 1452, 1956, 2400, 3228], [0, 389, 648, 1296]);
        IOReportChannel Idle(string name, int count) => new("CPU Stats", "CPU Core Performance States", name, "",
            States: [("IDLE", 100), .. Enumerable.Range(0, count).Select(index => ($"V{index}", 0L))]);
        var interval = new IOReportInterval(
        [
            new("Energy Model", "", "CPU Energy", "mJ", Integer: 1500),
            new("Energy Model", "", "GPU Energy", "nJ", Integer: 3_000_000_000),
            new("Energy Model", "", "ANE0", "mJ", Integer: 150),
            new("Energy Model", "", "ANE1", "mJ", Integer: 150),
            new("Energy Model", "", "DRAM0", "uJ", Integer: 750_000),
            new("Energy Model", "", "GPU SRAM0", "mJ", Integer: 999),
            new("Energy Model", "", "EACC_CPU0", "mJ", Integer: -1), // an invalid sentinel: left out
            new("CPU Stats", "CPU Core Performance States", "ECPU0", "",
                States: [("IDLE", 50), ("V0P5", 0), ("V1P4", 25), ("V2P3", 0), ("V3P2", 25), ("V4P1", 0)]),
            Idle("ECPU1", 5),
            new("CPU Stats", "CPU Core Performance States", "PCPU0", "",
                States: [("DOWN", 0), ("IDLE", 10), ("V0", 0), ("V1", 0), ("V2", 0), ("V3", 0), ("V4", 0), ("V5", 0), ("V6", 90)]),
            new("CPU Stats", "CPU Complex Performance States", "PCPU", "", States: [("IDLE", 1), ("V0", 1)]), // the cluster channels are not needed
            new("GPU Stats", "GPU Performance States", "GPUPH", "", States: [("OFF", 50), ("P1", 0), ("P2", 25), ("P3", 25)]),
        ], 1.5);

        var metrics = SocMetricsReader.Interpret(interval, tables);
        Near(1, metrics.CpuPower);
        Near(2, metrics.GpuPower);
        Near(0.2, metrics.AnePower);
        Near(0.5, metrics.DramPower);
        Near((1338 + 600) / 2.0, metrics.ClusterClockMhz['E']); // ECPU0 half at 972, half at 1704 MHz; ECPU1 idle at the lowest clock
        Near(3228, metrics.ClusterClockMhz['P']);
        Near(972, metrics.GpuClockMhz);
        Near(50, metrics.GpuActivePercent);

        // without tables (a VM, an unknown chip) only the power
        Assert.Empty(SocMetricsReader.Interpret(interval, null).ClusterClockMhz);
    }

    [Fact]
    public void Ultra_and_m5_channels_are_summed_and_tiered()
    {
        var tables = new SocFrequencyTables([1200, 4000], [1400, 4600], []);
        var interval = new IOReportInterval(
        [
            new("Energy Model", "", "DIE_0_CPU Energy", "mJ", Integer: 3000),
            new("Energy Model", "", "DIE_1_CPU Energy", "mJ", Integer: 1000),
            new("CPU Stats", "CPU Core Performance States", "MCPU0", "", States: [("IDLE", 0), ("V0", 0), ("V1", 10)]),
            new("CPU Stats", "CPU Core Performance States", "PCPU0", "", States: [("IDLE", 0), ("V0", 10), ("V1", 0)]),
        ], 2);

        var metrics = SocMetricsReader.Interpret(interval, tables);
        Near(2, metrics.CpuPower);
        Near(4000, metrics.ClusterClockMhz['M']); // M5 Pro/Max without E cores: the middle tier on the second table
        Near(1400, metrics.ClusterClockMhz['P']);
        Assert.Equal('E', SocMetricsReader.TierOf("EACC_ECPU2"));
        Assert.Equal('M', SocMetricsReader.TierOf("PACC0_MCPU1"));
        Assert.Equal('P', SocMetricsReader.TierOf("DIE_1_PCPU0"));
        Assert.Null(SocMetricsReader.TierOf("GPUPH"));
    }

    [Fact]
    public void A_frozen_or_spiking_power_counter_gives_no_value()
    {
        // macOS 27: a frozen CPU counter reads 0 under load – no value instead of a wrong 0 W
        Assert.Null(MacSensorMath.FilterPower(0, mayFreeze: true, systemPower: 14, cpuLoadPercent: 60, osMajorVersion: 27));
        Assert.Equal(0, MacSensorMath.FilterPower(0, mayFreeze: true, systemPower: 6, cpuLoadPercent: 3, osMajorVersion: 27));  // idle: 0 is believable
        Assert.Equal(0, MacSensorMath.FilterPower(0, mayFreeze: true, systemPower: 14, cpuLoadPercent: 60, osMajorVersion: 15)); // before macOS 27
        Assert.Equal(0, MacSensorMath.FilterPower(0, mayFreeze: false, systemPower: 14, cpuLoadPercent: 60, osMajorVersion: 27)); // the GPU never freezes

        // the catch-up spike after a freeze (617 W on a 7 W system)
        Assert.Null(MacSensorMath.FilterPower(617, mayFreeze: true, systemPower: 7, cpuLoadPercent: 20, osMajorVersion: 27));
        Assert.Equal(150, MacSensorMath.FilterPower(150, mayFreeze: true, systemPower: 7, cpuLoadPercent: 20, osMajorVersion: 27)); // ≤ 10 × 7 + 100
        Assert.Equal(617, MacSensorMath.FilterPower(617, mayFreeze: true, systemPower: null, cpuLoadPercent: 20, osMajorVersion: 27)); // no system power: no limit
        Assert.Null(MacSensorMath.FilterPower(-0.5, mayFreeze: false, systemPower: 7, cpuLoadPercent: 20, osMajorVersion: 15));
        Assert.Null(MacSensorMath.FilterPower(null, mayFreeze: false, systemPower: 7, cpuLoadPercent: 20, osMajorVersion: 15));
    }

    // ---- Mach: load and memory --------------------------------------------------------------------------------------------

    [Fact]
    public void The_cpu_load_comes_from_tick_deltas_that_wrap()
    {
        CoreTicks[] previous = [new(100, 50, 850, 0), new(uint.MaxValue - 9, 0, 0, 0), new(5, 5, 5, 5)];
        CoreTicks[] current = [new(150, 100, 900, 0), new(10, 0, 20, 0), new(5, 5, 5, 5)];
        var (perCore, total) = MacSensorMath.CpuLoad(previous, current);
        Near(100.0 / 150 * 100, perCore[0]);
        Near(50, perCore[1]); // 20 user ticks across the wrap, 20 idle
        Assert.True(double.IsNaN(perCore[2])); // no tick in between: no value
        Near(120.0 / 190 * 100, total);
    }

    [Fact]
    public void Memory_is_computed_from_vm_statistics_as_activity_monitor_shows_it()
    {
        var statistics = new byte[MacSensorMath.VmStatisticsRev1Bytes];
        void Pages(int offset, uint pages) => BinaryPrimitives.WriteUInt32LittleEndian(statistics.AsSpan(offset), pages);
        Pages(0, 50_000);    // free
        Pages(4, 300_000);   // active
        Pages(12, 100_000);  // wired
        Pages(88, 10_000);   // purgeable
        Pages(128, 50_000);  // compressor
        Pages(136, 200_000); // external (file-backed)
        Pages(140, 400_000); // internal (anonymous)
        const ulong pageSize = 16384; // the kernel page of Apple Silicon, also for an x64 process under Rosetta
        const ulong total = 18UL * 1024 * 1024 * 1024;
        var swap = new SwapUsage { Total = 2UL << 30, Used = 1UL << 29 };

        var memory = MacSensorMath.Memory(statistics, pageSize, total, swap, memoryStatusLevel: 63)!.Value;
        Assert.Equal(390_000UL * pageSize, memory.AppMemory);
        Assert.Equal(100_000UL * pageSize, memory.Wired);
        Assert.Equal(50_000UL * pageSize, memory.Compressed);
        Assert.Equal(210_000UL * pageSize, memory.CachedFiles);
        Assert.Equal(540_000UL * pageSize, memory.Used); // App + Wired + Compressed
        Assert.Equal(total - 540_000UL * pageSize, memory.Available);
        Assert.Equal((1UL << 29, 2UL << 30), (memory.SwapUsed, memory.SwapTotal));
        Assert.Equal(37, memory.PressurePercent);

        Assert.Null(MacSensorMath.Memory(statistics.AsSpan(0, 100), pageSize, total, null, null)); // an older, shorter struct
        Assert.Null(MacSensorMath.Memory(statistics, pageSize, 0, null, null));
        Assert.Null(MacSensorMath.Memory(statistics, pageSize, total, null, null)!.Value.PressurePercent);
    }

    // ---- Network and disks: rates over the real time, counters that wrap or reset --------------------------------------------

    [Fact]
    public void Rates_handle_wrapping_and_reset_counters()
    {
        Near(1000, MacSensorMath.Rate(1000, 3000, 2));
        Near(0, MacSensorMath.Rate(3000, 3000, 1));
        Near(500, MacSensorMath.Rate(ulong.MaxValue - 99, 400, 1));                 // a 64-bit counter wrapped
        Near(1500, MacSensorMath.Rate(uint.MaxValue - 499, 1000, 1, counterBits: 32)); // a 32-bit counter wrapped
        Assert.Null(MacSensorMath.Rate(10_000_000_000, 500, 1));                    // the interface came back: reset, no rate
        Assert.Null(MacSensorMath.Rate(1000, 3000, 0));
        Assert.Null(MacSensorMath.Rate(1000, 3000, double.NaN));
    }

    [Fact]
    public void Counter_rates_need_100_ms_and_keep_their_baseline_over_a_new_discovery()
    {
        static long At(double seconds) => (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
        static MacTick Tick(bool afterSleep = false) => new(new Dictionary<string, double>(StringComparer.Ordinal), 0, afterSleep);
        static CoreTicks[] Ticks(uint busy, uint idle) => [new(busy, 0, idle, 0)];
        var window = new CounterWindow<CoreTicks[]>();

        // the first poll only takes the baseline
        Assert.Null(window.Advance(Ticks(0, 0), At(10), afterSleep: false));
        var first = Tick();
        window.RepeatLast(first);
        Assert.Empty(first.Values);

        // a full window: the load over one second
        var full = window.Advance(Ticks(25, 75), At(11), afterSleep: false)!.Value;
        Assert.Equal(1.0, full.Seconds, 6);
        var tick = Tick();
        window.Set(tick, "mach/cpu/load/0", MacSensorMath.CpuLoad(full.Previous, Ticks(25, 75)).PerCore[0]);
        Near(25, tick.ValueOf("mach/cpu/load/0"));

        // the hardware changed: the hub discovers and polls again 5 ms later – 1 busy tick of 10 ms would be 100 %; the last load is repeated
        Assert.Null(window.Advance(Ticks(26, 75), At(11.005), afterSleep: false));
        var again = Tick();
        window.RepeatLast(again);
        Near(25, again.ValueOf("mach/cpu/load/0"));

        // the next tick measures from the kept baseline over the whole second
        var next = window.Advance(Ticks(75, 125), At(12), afterSleep: false)!.Value;
        Assert.Equal(1.0, next.Seconds, 6);
        Near(50, MacSensorMath.CpuLoad(next.Previous, Ticks(75, 125)).PerCore[0]);

        // after a sleep: a new baseline, nothing repeated
        Assert.Null(window.Advance(Ticks(80, 9000), At(13), afterSleep: true));
        var woken = Tick(afterSleep: true);
        window.RepeatLast(woken);
        Assert.Empty(woken.Values);

        Assert.Equal(CounterWindowKind.Baseline, MacSensorMath.ClassifyWindow(hasBaseline: false, 1, afterSleep: false));
        Assert.Equal(CounterWindowKind.Baseline, MacSensorMath.ClassifyWindow(hasBaseline: true, -1, afterSleep: false));
        Assert.Equal(CounterWindowKind.TooShort, MacSensorMath.ClassifyWindow(hasBaseline: true, 0.099, afterSleep: false));
        Assert.Equal(CounterWindowKind.Full, MacSensorMath.ClassifyWindow(hasBaseline: true, 0.25, afterSleep: false));
    }

    [Fact]
    public void A_sleep_is_seen_on_the_clock_that_counts_it()
    {
        const ulong second = 1_000_000_000;
        Assert.False(MacSensorMath.IsAfterSleep(0, 500 * second));               // the first tick
        Assert.False(MacSensorMath.IsAfterSleep(100 * second, 101 * second));    // one second
        Assert.False(MacSensorMath.IsAfterSleep(100 * second, 110 * second));    // the slowest poll interval
        Assert.True(MacSensorMath.IsAfterSleep(100 * second, 3700 * second));    // an hour with the lid closed
        Assert.False(MacSensorMath.IsAfterSleep(100 * second, 50 * second));     // never backwards
    }

    [Fact]
    public void Interface_counters_are_read_from_ifmibdata()
    {
        var wifi = NetworkCounters.Parse(IfMibData("en0", 0x8863, NetworkCounters.TypeEthernet, 123_456_789_012, 9_876_543_210, 1_200_000_000), 4);
        Assert.Equal(new InterfaceCounters("en0", 4, NetworkCounters.TypeEthernet, true, 123_456_789_012, 9_876_543_210, 1_200_000_000), wifi);
        Assert.False(NetworkCounters.Parse(IfMibData("en7", 0x8802, NetworkCounters.TypeEthernet, 0, 0, 0), 9)?.IsUp); // down
        Assert.Null(NetworkCounters.Parse(IfMibData("lo0", 0x8049, 0x18, 1, 1, 0), 1));   // the loopback
        Assert.Null(NetworkCounters.Parse(new byte[60], 2));                               // too short

        InterfaceCounters Interface(string name, byte type = NetworkCounters.TypeEthernet) => new(name, 1, type, true, 0, 0, 0);
        Assert.True(NetworkCounters.IsShown(Interface("en0")));
        Assert.True(NetworkCounters.IsShown(Interface("en12")));
        Assert.False(NetworkCounters.IsShown(Interface("awdl0")));
        Assert.False(NetworkCounters.IsShown(Interface("llw0")));
        Assert.False(NetworkCounters.IsShown(Interface("bridge0", 0xD1)));
        Assert.False(NetworkCounters.IsShown(Interface("utun3", 0x35)));
        Assert.False(NetworkCounters.IsShown(Interface("vmenet0")));
        Assert.False(NetworkCounters.IsShown(Interface("anpi1")));
        Assert.False(NetworkCounters.IsShown(Interface("enx")));
    }

    [Fact]
    public void Network_interfaces_are_named_by_their_service_and_the_primary_one_is_the_first_active_service()
    {
        List<MacNetworkService> services =
        [
            new("Ethernet", "en0", "Ethernet", false, 0, null),   // first in the order, but no cable
            new("WLAN", "en1", "AirPort", true, 1, null),
            new("USB 10/100/1000 LAN", "en5", "Ethernet", true, 2, 1_000_000_000),
        ];
        List<InterfaceCounters> interfaces =
        [
            new("en0", 4, NetworkCounters.TypeEthernet, false, 0, 0, 0),
            new("en1", 5, NetworkCounters.TypeEthernet, true, 5_000, 1_000, 0),
            new("en5", 9, NetworkCounters.TypeEthernet, true, 90_000, 9_000, 0),
        ];

        Assert.Equal("WLAN (en1)", NetworkNames.DisplayName("en1", services));
        Assert.Equal("en7", NetworkNames.DisplayName("en7", services));
        Assert.Equal("en1", NetworkNames.DisplayName("en1", null));
        Assert.Equal("en1", NetworkNames.PrimaryInterface(interfaces, services));
        Assert.Equal("en5", NetworkNames.PrimaryInterface(interfaces, null)); // without the services: the busiest one that is up
        Assert.Null(NetworkNames.PrimaryByService(interfaces, null));
        Assert.Null(NetworkNames.PrimaryInterface([], services));
    }

    // ---- Battery and GPU --------------------------------------------------------------------------------------------------

    [Fact]
    public void The_battery_of_apple_silicon_reports_percent_and_raw_milliampere_hours()
    {
        var battery = BatteryState.From(new BatteryProperties(true, CurrentCapacity: 81, MaxCapacity: 100, RawCurrentCapacityMah: 4_700,
            RawMaxCapacityMah: 5_812, NominalChargeCapacityMah: 5_900, DesignCapacityMah: 6_249, VoltageMillivolts: 12_400, AmperageMilliamps: -1_250,
            TemperatureCentidegrees: 3_050, CycleCount: 212, IsCharging: false, ExternalConnected: false, TimeRemainingMinutes: 245))!;

        Near(81, battery.ChargePercent);
        Near(5_812.0 / 6_249 * 100, battery.HealthPercent);
        Near(12.4, battery.Voltage);
        Near(-1.25, battery.Current);
        Near(-15.5, battery.Power);
        Near(15.5, battery.DischargePower);
        Near(0, battery.ChargePower);
        Near(30.5, battery.Temperature);
        Near(4_700 * 12.4, battery.RemainingEnergyMwh);
        Assert.Equal((212, 245), (battery.CycleCount, battery.MinutesRemaining));
    }

    [Fact]
    public void The_battery_of_an_intel_mac_reports_milliampere_hours_and_a_charging_current()
    {
        var battery = BatteryState.From(new BatteryProperties(true, CurrentCapacity: 3_000, MaxCapacity: 6_000, null, null, null, DesignCapacityMah: 6_669,
            VoltageMillivolts: 12_600, AmperageMilliamps: 2_000, TemperatureCentidegrees: 2_990, CycleCount: 480, IsCharging: true,
            ExternalConnected: true, TimeRemainingMinutes: 90))!;

        Near(50, battery.ChargePercent);
        Near(6_000.0 / 6_669 * 100, battery.HealthPercent);
        Near(25.2, battery.ChargePower);
        Near(0, battery.DischargePower);
        Near(3_000 * 12.6, battery.RemainingEnergyMwh);
        Assert.Null(battery.MinutesRemaining); // on mains power there is no time left on battery

        // a current that went through an unsigned 32-bit path comes back negative
        var wrapped = BatteryState.From(new BatteryProperties(true, 50, 100, null, null, null, 5_000, 11_000, 4_294_966_296, null, 1, false, false, null))!;
        Near(-1, wrapped.Current);
    }

    [Fact]
    public void A_battery_service_that_is_not_installed_or_reads_only_zeros_is_no_battery()
    {
        Assert.Null(BatteryState.From(new BatteryProperties(false, 100, 100, null, null, null, 6_000, 12_000, 0, 3_000, 10, false, true, null)));
        Assert.Null(BatteryState.From(new BatteryProperties(null, 0, 0, null, null, null, 0, 0, 0, 0, 0, false, true, null))); // Mac Studio, macOS 27.2
    }

    [Fact]
    public void Gpu_statistics_are_read_for_apple_amd_and_intel_graphics()
    {
        var apple = GpuSample.From(0, "Apple M3 Pro", 18, new Dictionary<string, double>
        {
            ["Device Utilization %"] = 37, ["Renderer Utilization %"] = 35, ["Tiler Utilization %"] = 12, ["In use system memory"] = 1_610_612_736,
        });
        Assert.Equal((37.0, 35.0, 12.0, 1_610_612_736.0), (apple.LoadPercent, apple.RendererPercent, apple.TilerPercent, apple.MemoryUsedBytes));
        Assert.Null(apple.MemoryLoadPercent);
        Assert.Null(apple.Temperature);
        Assert.Equal("Apple M3 Pro GPU (18 Kerne)", apple.DisplayName("Apple M3 Pro", isAppleSilicon: true));

        var amd = GpuSample.From(1, "AMD Radeon Pro 5500M", null, new Dictionary<string, double>
        {
            ["Device Utilization %"] = 0, ["GPU Activity(%)"] = 64, ["Temperature(C)"] = 71, ["Fan Speed(%)"] = 44, ["Core Clock(MHz)"] = 1300,
            ["Memory Clock(MHz)"] = 1500, ["Total Power(W)"] = 38, ["vramUsedBytes"] = 2_147_483_648, ["vramFreeBytes"] = 6_442_450_944,
        });
        Assert.Equal(64, amd.LoadPercent); // AMD's Device Utilization stays 0
        Assert.Equal((71.0, 44.0, 1300.0, 1500.0, 38.0), (amd.Temperature, amd.FanPercent, amd.CoreClockMhz, amd.MemoryClockMhz, amd.PowerWatts));
        Near(25, amd.MemoryLoadPercent);
        Assert.Equal("AMD Radeon Pro 5500M", amd.DisplayName("Intel(R) Core(TM) i9-9880H", isAppleSilicon: false));

        var intel = GpuSample.From(0, null, null, new Dictionary<string, double> { ["Device Utilization %"] = 120, ["Temperature(C)"] = 0 });
        Assert.Equal(100, intel.LoadPercent);
        Assert.Null(intel.Temperature); // 0 = no sensor
        Assert.Equal("Grafik", intel.DisplayName("", isAppleSilicon: false));
        Assert.True(GpuSample.IsModelIdentifier("Mac15,6"));
        Assert.True(GpuSample.IsModelIdentifier("MacBookPro16,1"));
        Assert.False(GpuSample.IsModelIdentifier("AMD Radeon Pro 5500M"));
        Assert.False(GpuSample.IsModelIdentifier("Apple M3 Pro"));
    }

    // ---- The catalog: hardware, order, roles, status ----------------------------------------------------------------------

    [Fact]
    public void An_apple_silicon_catalog_gets_its_roles_and_its_hardware_in_order()
    {
        var builder = new MacCatalogBuilder("Apple M3 Pro", isAppleSilicon: true);
        builder.AddCluster('P');
        builder.AddCluster('E');
        builder.AddHardware("gpu/0", "Apple M3 Pro GPU (18 Kerne)", HardwareKind.Gpu);
        builder.GpuKey = "gpu/0";
        builder.AddHardware("disk/disk4", "Samsung PSSD T7", HardwareKind.Storage);
        builder.AddHardware("disk/disk0", "APPLE SSD AP0512Z", HardwareKind.Storage);
        builder.InternalDiskKey = "disk/disk0";
        builder.AddHardware("net/en0", "WLAN (en0)", HardwareKind.Network);
        builder.AddHardware("net/en5", "USB LAN (en5)", HardwareKind.Network);
        builder.PrimaryNetworkKey = "net/en5";
        builder.SystemPowerKey = "smc/PSTR";
        builder.HasBattery = true;
        Add(builder, "mach/cpu/load/total", MacCatalogBuilder.CpuKey, SensorKind.Load);
        Add(builder, "mach/cpu/load/P", builder.ClusterOrCpu('P'), SensorKind.Load);
        Add(builder, "mach/cpu/load/0", builder.ClusterOrCpu('E'), SensorKind.Load);
        Add(builder, "mach/memory/load", MacCatalogBuilder.MemoryKey, SensorKind.Load);
        Add(builder, "mach/memory/used", MacCatalogBuilder.MemoryKey, SensorKind.Data);
        Add(builder, "gpu/0/load", "gpu/0", SensorKind.Load);
        Add(builder, "disk/disk4/activity", "disk/disk4", SensorKind.Load);
        Add(builder, "disk/disk0/activity", "disk/disk0", SensorKind.Load);
        Add(builder, "net/en0/download", "net/en0", SensorKind.Throughput);
        Add(builder, "net/en0/upload", "net/en0", SensorKind.Throughput);
        Add(builder, "net/en5/download", "net/en5", SensorKind.Throughput);
        Add(builder, "net/en5/upload", "net/en5", SensorKind.Throughput);
        Add(builder, "battery/charge", MacCatalogBuilder.BatteryKey, SensorKind.Level);
        Add(builder, "battery/power", MacCatalogBuilder.BatteryKey, SensorKind.Power);
        Add(builder, "smc/Tf04", builder.HardwareOf(SmcGroup.Cpu, SmcQuantity.Temperature, 'P'), SensorKind.Temperature);
        Add(builder, "smc/Te05", builder.HardwareOf(SmcGroup.Cpu, SmcQuantity.Temperature, 'E'), SensorKind.Temperature);
        Add(builder, "smc/TC0P", builder.HardwareOf(SmcGroup.Cpu, SmcQuantity.Temperature), SensorKind.Temperature); // an unknown key here
        Add(builder, "smc/TH0x", builder.HardwareOf(SmcGroup.Storage, SmcQuantity.Temperature), SensorKind.Temperature);
        Add(builder, "smc/PPBR", builder.HardwareOf(SmcGroup.Battery, SmcQuantity.Power), SensorKind.Power);
        Add(builder, "smc/PSTR", builder.HardwareOf(SmcGroup.PowerSupply, SmcQuantity.Power), SensorKind.Power);
        Add(builder, "smc/VD0R", builder.HardwareOf(SmcGroup.Mainboard, SmcQuantity.Voltage), SensorKind.Voltage);
        Add(builder, "smc/TaLP", builder.HardwareOf(SmcGroup.Ambient, SmcQuantity.Temperature), SensorKind.Temperature);
        Add(builder, "smc/F0Ac", MacCatalogBuilder.FansKey, SensorKind.Fan);
        Add(builder, "smc/F1Ac", MacCatalogBuilder.FansKey, SensorKind.Fan);
        Add(builder, "smc/cpu-max", MacCatalogBuilder.CpuKey, SensorKind.Temperature);
        Add(builder, "smc/cpu-average", MacCatalogBuilder.CpuKey, SensorKind.Temperature);
        Add(builder, "smc/gpu-max", "gpu/0", SensorKind.Temperature);
        Add(builder, "hid/NAND CH0 temp", "disk/disk0", SensorKind.Temperature);
        Add(builder, "hid/PMU tdie1", MacCatalogBuilder.CpuKey, SensorKind.Temperature);
        Add(builder, "ioreport/cpu-power", MacCatalogBuilder.CpuKey, SensorKind.Power);
        Add(builder, "ioreport/gpu-power", "gpu/0", SensorKind.Power);
        Add(builder, "ioreport/clock/E", builder.ClusterOrCpu('E'), SensorKind.Clock);
        Add(builder, "ioreport/clock/P", builder.ClusterOrCpu('P'), SensorKind.Clock);

        var catalog = builder.Build(7);
        Assert.Equal(7, catalog.Version);
        Assert.Equal(new Dictionary<SensorRole, string>
        {
            [SensorRole.CpuTemperature] = "smc/cpu-max", // the hottest core – not the unknown TC0P
            [SensorRole.CpuLoad] = "mach/cpu/load/total",
            [SensorRole.CpuPower] = "ioreport/cpu-power",
            [SensorRole.CpuClock] = "ioreport/clock/P",
            [SensorRole.GpuTemperature] = "smc/gpu-max",
            [SensorRole.GpuLoad] = "gpu/0/load",
            [SensorRole.GpuPower] = "ioreport/gpu-power",
            [SensorRole.MemoryLoad] = "mach/memory/load",
            [SensorRole.MemoryUsed] = "mach/memory/used",
            [SensorRole.DriveTemperature] = "smc/TH0x",
            [SensorRole.DriveActivity] = "disk/disk0/activity", // the internal SSD, not the first disk
            [SensorRole.NetworkDownload] = "net/en5/download",  // the primary interface
            [SensorRole.NetworkUpload] = "net/en5/upload",
            [SensorRole.BatteryCharge] = "battery/charge",
            [SensorRole.BatteryPower] = "battery/power",
            [SensorRole.FanSpeed] = "smc/F0Ac",
            [SensorRole.SystemPower] = "smc/PSTR",
        }, catalog.Sensors.Where(sensor => sensor.Role != SensorRole.None).ToDictionary(sensor => sensor.Role, sensor => sensor.Key));

        // the processor with its clusters, then GPU, memory, drives, network, battery, fans, power, board
        Assert.Equal(["mac/cpu", "mac/cpu/P", "mac/cpu/E", "gpu/0", "mac/memory", "disk/disk4", "disk/disk0", "net/en0", "net/en5", "mac/battery",
            "mac/fans", "mac/power", "mac/board"], catalog.Hardware.Select(hardware => hardware.Key));
        Assert.Equal(("P-Cluster", "mac/cpu"), (catalog.FindHardware("mac/cpu/P")?.Name, catalog.FindHardware("mac/cpu/P")?.ParentKey));
        Assert.Equal("mac/power", catalog.Find("smc/VD0R")?.HardwareKey);
        Assert.Equal("mac/battery", catalog.Find("smc/PPBR")?.HardwareKey);
        Assert.Equal("disk/disk0", catalog.Find("smc/TH0x")?.HardwareKey);
        Assert.Equal("mac/board", catalog.Find("smc/TaLP")?.HardwareKey);

        // within a hardware: temperatures before loads before power; the order numbers follow the catalog
        Assert.Equal(["smc/TC0P", "smc/cpu-max", "smc/cpu-average", "hid/PMU tdie1", "mach/cpu/load/total", "ioreport/cpu-power"],
            catalog.SensorsOf("mac/cpu").Select(sensor => sensor.Key));
        Assert.Equal(Enumerable.Range(0, catalog.Sensors.Count), catalog.Sensors.Select(sensor => sensor.Order));
    }

    [Fact]
    public void An_intel_catalog_takes_the_peci_maximum_the_package_power_and_the_board()
    {
        var builder = new MacCatalogBuilder("Intel(R) Core(TM) i9-9880H CPU @ 2.30GHz", isAppleSilicon: false);
        foreach (var key in new[] { "smc/TC0P", "smc/TC0D", "smc/TCXC", "smc/PCPC", "smc/PC0C", "smc/TG0D" })
        {
            Add(builder, key, MacCatalogBuilder.CpuKey, key.StartsWith("smc/P", StringComparison.Ordinal) ? SensorKind.Power : SensorKind.Temperature);
        }

        builder.AddHardware("gpu/0", "Intel UHD Graphics 630", HardwareKind.Gpu);
        builder.AddHardware("gpu/1", "AMD Radeon Pro 5500M", HardwareKind.Gpu);
        Add(builder, "gpu/0/load", "gpu/0", SensorKind.Load);
        Add(builder, "gpu/1/load", "gpu/1", SensorKind.Load);
        Add(builder, "gpu/1/temperature", "gpu/1", SensorKind.Temperature);
        Add(builder, "gpu/1/power", "gpu/1", SensorKind.Power);
        Add(builder, "gpu/1/memory-load", "gpu/1", SensorKind.Load);
        Add(builder, "smc/Tm0P", MacCatalogBuilder.BoardKey, SensorKind.Temperature);
        Add(builder, "smc/PSTR", MacCatalogBuilder.PowerKey, SensorKind.Power);

        var roles = builder.Build(1).Sensors.Where(sensor => sensor.Role != SensorRole.None).ToDictionary(sensor => sensor.Role, sensor => sensor.Key);
        Assert.Equal("smc/TCXC", roles[SensorRole.CpuTemperature]);
        Assert.Equal("smc/PCPC", roles[SensorRole.CpuPower]);
        Assert.Equal("gpu/1/temperature", roles[SensorRole.GpuTemperature]); // the AMD card's own sensor before the SMC's
        Assert.Equal("gpu/0/load", roles[SensorRole.GpuLoad]);
        Assert.Equal("gpu/1/power", roles[SensorRole.GpuPower]);
        Assert.Equal("gpu/1/memory-load", roles[SensorRole.GpuMemoryLoad]);
        Assert.Equal("smc/Tm0P", roles[SensorRole.MotherboardTemperature]);
        Assert.Equal("smc/PSTR", roles[SensorRole.SystemPower]); // no SystemPowerKey decided: PSTR
        Assert.False(roles.ContainsKey(SensorRole.CpuClock));     // Intel Macs have no live clock without root
    }

    [Fact]
    public void Role_candidates_match_exactly_or_with_one_wildcard()
    {
        Assert.True(MacSensorRoles.Matches("gpu/*/load", "gpu/1/load"));
        Assert.False(MacSensorRoles.Matches("gpu/*/load", "gpu/1/memory-load"));
        Assert.True(MacSensorRoles.Matches("smc/F*Ac", "smc/F2Ac"));
        Assert.True(MacSensorRoles.Matches("hid/NAND*", "hid/NAND CH1 temp"));
        Assert.False(MacSensorRoles.Matches("smc/PSTR", "smc/PSTR2"));

        var roles = MacSensorRoles.Assign(["smc/F1Ac", "smc/F0Ac", "net/en1/download", "net/en0/download"], new MacRoleContext(false));
        Assert.Equal(SensorRole.FanSpeed, roles["smc/F0Ac"]);               // the first fan by its key
        Assert.Equal(SensorRole.NetworkDownload, roles["net/en1/download"]); // no primary known: the first in the catalog
        Assert.Equal(2, roles.Count);
    }

    [Fact]
    public void The_system_power_is_pstr_unless_a_desktop_reads_0_there()
    {
        static Dictionary<string, double> Readings(params (string Key, double Watts)[] readings) =>
            readings.ToDictionary(reading => reading.Key, reading => reading.Watts);

        Assert.Equal("smc/PSTR", MacSensorRoles.SystemPowerKey(Readings(("PSTR", 12.3), ("PDTR", 0)), hasBattery: true));
        Assert.Equal("smc/PSTR", MacSensorRoles.SystemPowerKey(Readings(("PSTR", 0), ("PD0R", 30)), hasBattery: true)); // a laptop: PD0R counts the charging
        Assert.Equal("smc/PDTR", MacSensorRoles.SystemPowerKey(Readings(("PSTR", 0), ("PDTR", 45)), hasBattery: false)); // Mac Studio
        Assert.Equal("smc/PD0R", MacSensorRoles.SystemPowerKey(Readings(("PSTR", 0), ("PDTR", 0), ("PD0R", 30)), hasBattery: false));
        Assert.Equal("smc/PSTR", MacSensorRoles.SystemPowerKey(Readings(("PSTR", 0)), hasBattery: false));
        Assert.Null(MacSensorRoles.SystemPowerKey(Readings(), hasBattery: false));
    }

    [Fact]
    public void Placeholders_stand_in_for_hardware_nobody_found_and_unused_hardware_is_left_out()
    {
        var builder = new MacCatalogBuilder("Apple M2", isAppleSilicon: true); // a Mac where no disk and no GPU statistics were found
        Add(builder, "smc/TH0x", builder.HardwareOf(SmcGroup.Storage, SmcQuantity.Temperature), SensorKind.Temperature);
        Add(builder, "smc/Tg0f", builder.HardwareOf(SmcGroup.Gpu, SmcQuantity.Temperature), SensorKind.Temperature);
        Add(builder, "mach/cpu/load/0", builder.ClusterOrCpu('P'), SensorKind.Load); // no clusters registered: the processor
        builder.AddSensor("mach/cpu/load/0", MacCatalogBuilder.MemoryKey, "doppelt", SensorKind.Load); // the first reader wins

        var catalog = builder.Build(1);
        Assert.Equal(["mac/cpu", "gpu/0", "disk/internal"], catalog.Hardware.Select(hardware => hardware.Key));
        Assert.Equal(("Apple M2 GPU", HardwareKind.Gpu), (catalog.FindHardware("gpu/0")?.Name, catalog.FindHardware("gpu/0")?.Kind));
        Assert.Equal(("Interne SSD", HardwareKind.Storage), (catalog.FindHardware("disk/internal")?.Name, catalog.FindHardware("disk/internal")?.Kind));
        Assert.Equal(MacCatalogBuilder.CpuKey, catalog.Find("mach/cpu/load/0")?.HardwareKey);
        Assert.Equal(3, catalog.Sensors.Count);
        Assert.Empty(new MacCatalogBuilder("", isAppleSilicon: false).Build(1).Hardware);
    }

    [Fact]
    public void Names_with_numbers_sort_naturally()
    {
        string[] names = ["P-Kern 10", "P-Kern 2", "E-Kern 1", "P-Kern 1", "disk10", "disk2"];
        Assert.Equal(["E-Kern 1", "P-Kern 1", "P-Kern 2", "P-Kern 10", "disk2", "disk10"],
            names.Order(Comparer<string>.Create(MacCatalogBuilder.NaturalCompare)));
    }

    [Fact]
    public void The_status_says_how_much_this_mac_gives()
    {
        Assert.Equal(SourceState.Unavailable, MacSourceStatus.Build(0, false, false, true, true, false).State); // never Full with zero sensors

        var vm = MacSourceStatus.Build(40, isVirtualMachine: true, false, hasSmc: false, false, false);
        Assert.Equal(SourceState.Limited, vm.State);
        Assert.Contains("Virtuelle Maschine", vm.Message, StringComparison.Ordinal);

        var rosetta = MacSourceStatus.Build(120, false, isTranslated: true, true, true, false);
        Assert.Equal((SourceState.Limited, "Die Apple-Silicon-Version installieren"), (rosetta.State, rosetta.Hint));

        Assert.Equal(SourceState.Limited, MacSourceStatus.Build(60, false, false, hasSmc: false, hasTemperatures: true, false).State);
        var full = MacSourceStatus.Build(142, false, false, true, true, false);
        Assert.Equal((SourceState.Full, "142 Sensoren", null, "macOS"), (full.State, full.Message, full.Hint, full.SourceName));
        Assert.Contains("macOS 27", MacSourceStatus.Build(142, false, false, true, true, cpuPowerFrozen: true).Hint, StringComparison.Ordinal);
    }

    // ---- system_profiler → SystemSummary ----------------------------------------------------------------------------------

    [Fact]
    public void An_m3_pro_macbook_pro_becomes_its_summary()
    {
        var profile = SystemProfilerParser.TryParse(Fixture("macbook-pro-m3-pro.json"));
        Assert.NotNull(profile);
        Assert.Equal(new MacHardwareProfile("MacBook Pro", "Mac15,6", "Apple M3 Pro", null, null, null, null, null, null, 18L << 30, "11881.121.1"),
            profile.Hardware); // "proc 12:6:6" is no core count
        Assert.Equal(new MacPowerProfile(212, "Good", 93, 81, false, null), profile.Power);
        Assert.Equal([new MacNetworkService("WLAN", "en0", "AirPort", true, 0, null), new MacNetworkService("Thunderbolt Bridge", "bridge0", "Bridge", false, 1, null)],
            profile.Network);
        Assert.Equal((true, true), (profile.Gpus[0].Displays[0].IsMain, profile.Gpus[0].Displays[0].IsInternal));
        Assert.Equal(("disk0", false), (profile.Drives[0].BsdName, profile.Drives[0].IsRemovable));
        Assert.Equal(("Micron", null), (profile.Memory?.Manufacturer, profile.Memory?.IsUpgradeable));

        var facts = new MacSystemFacts
        {
            ChipName = "Apple M3 Pro", IsAppleSilicon = true, ModelIdentifier = "Mac15,6", OsVersion = "15.5", OsBuild = "24F74", PhysicalCores = 12,
            LogicalCores = 12, PerformanceLevels = [new("Performance", 6, 6), new("Efficiency", 6, 6)], MemoryBytes = 18L << 30, MaxClockMhz = 4056,
            L1CacheKb = 128, L2CacheKb = 16384, CpuFlags = ["AdvSIMD", "FEAT_AES", "FEAT_SHA256", "FEAT_SHA3", "FEAT_BF16"], BootTime = Now.AddHours(-126.25),
            Battery = BatteryState.From(new BatteryProperties(true, 81, 100, 4_700, 5_812, 5_900, 6_249, 12_400, -1_250, 3_050, 212, false, false, 245)),
        };

        var summary = MacSummaryBuilder.Build(facts, profile, "ANNAS-MACBOOK", Now);
        Assert.Equal(new OsSummary("macOS Sequoia", "15.5", "24F74", "arm64", null, TimeSpan.FromHours(126.25)), summary.Os);
        Assert.Equal(new ComputerSummary("ANNAS-MACBOOK", "MacBook Pro (Mac15,6)", "Apple"), summary.Computer);
        var cpu = summary.Cpu!;
        Assert.Equal(("Apple M3 Pro", "Apple", 12, 12, 6, 6, 1), (cpu.Name, cpu.Vendor, cpu.Cores, cpu.Threads, cpu.PerformanceCores, cpu.EfficiencyCores, cpu.Packages));
        Assert.Equal((null, 4056, 128, 16384, null), (cpu.BaseClockMhz, cpu.MaxClockMhz, cpu.L1CacheKb, cpu.L2CacheKb, cpu.L3CacheKb));
        Assert.Equal(["NEON", "AES", "SHA", "SHA3", "BF16"], cpu.Features);
        Assert.Equal([new GpuSummary("Apple M3 Pro (18 Kerne)", "Apple")], summary.Gpus);
        Assert.Equal((18L << 30, "LPDDR5"), (summary.Memory?.TotalBytes, summary.Memory?.Type));
        Assert.Empty(summary.Memory!.Modules); // unified memory
        Assert.Equal(new MotherboardSummary("Apple", "Mac15,6", "Apple", "11881.121.1"), summary.Motherboard);
        Assert.Equal([new DriveSummary("APPLE SSD AP0512Z", 500_277_790_720, "NVMe", DriveKind.Nvme)], summary.Drives);
        Assert.Equal([new DisplaySummary("Liquid Retina XDR", 3024, 1964, 120)], summary.Displays);
        Assert.Equal([new NetworkAdapterSummary("WLAN (en0)", NetworkKind.WiFi), new NetworkAdapterSummary("Thunderbolt Bridge (bridge0)", NetworkKind.Virtual)],
            summary.NetworkAdapters);
        var battery = summary.Battery!;
        Assert.Equal((212, "Li-ion"), (battery.Cycles, battery.Chemistry));
        Near(6_249 * 12.4, battery.DesignCapacityMwh);
        Near(5_812 * 12.4, battery.FullChargeCapacityMwh);
        Near(93.0, battery.HealthPercent, 0.05);
    }

    [Fact]
    public void An_intel_imac_becomes_its_summary()
    {
        var profile = SystemProfilerParser.TryParse(Fixture("imac-intel-2019.json"));
        Assert.NotNull(profile);
        Assert.Equal(new MacHardwareProfile("iMac", "iMac19,1", null, "6-Core Intel Core i5", 3700, 6, 1, 256, 9216, 16L << 30, "2075.100.3.0.3"),
            profile.Hardware);
        Assert.Equal((true, 2), (profile.Memory?.IsUpgradeable, profile.Memory?.Modules.Count));
        Assert.Equal([false, false], profile.Drives.Select(drive => drive.IsRemovable));
        Assert.Null(profile.Power);
        Assert.Equal((false, false), (profile.Gpus[0].Displays[1].IsMain, profile.Gpus[0].Displays[1].IsInternal));

        var facts = new MacSystemFacts
        {
            ChipName = "Intel(R) Core(TM) i5-9600K CPU @ 3.70GHz", ModelIdentifier = "iMac19,1", OsVersion = "15.5", OsBuild = "24F74",
            PhysicalCores = 6, LogicalCores = 6, MemoryBytes = 16L << 30, NominalClockMhz = 3700, L1CacheKb = 32, L2CacheKb = 256, L3CacheKb = 9216,
            CpuFlags = ["FPU", "VME", "SSE3", "SSE4.1", "SSE4.2", "POPCNT", "AES", "AVX1.0", "RDRAND", "AVX2", "BMI2", "SGX"],
        };

        var summary = MacSummaryBuilder.Build(facts, profile, "Buero-iMac", Now);
        Assert.Equal(("macOS Sequoia", "x64", null), (summary.Os?.Name, summary.Os?.Architecture, summary.Os?.Uptime));
        Assert.Equal("iMac (iMac19,1)", summary.Computer?.Model);
        var cpu = summary.Cpu!;
        Assert.Equal(("Intel(R) Core(TM) i5-9600K CPU @ 3.70GHz", "Intel", 6, 6, null, null), (cpu.Name, cpu.Vendor, cpu.Cores, cpu.Threads, cpu.PerformanceCores, cpu.EfficiencyCores));
        Assert.Equal((3700, null, 256, 9216, 1), (cpu.BaseClockMhz, cpu.MaxClockMhz, cpu.L2CacheKb, cpu.L3CacheKb, cpu.Packages));
        Assert.Equal(["SSE4.2", "AVX", "AVX2", "AES"], cpu.Features);
        Assert.Equal([new GpuSummary("Radeon Pro 580X", "AMD", 8L << 30)], summary.Gpus);
        Assert.Equal((16L << 30, "DDR4"), (summary.Memory?.TotalBytes, summary.Memory?.Type));
        Assert.Equal(
        [
            new MemoryModuleSummary("BANK 0/ChannelA-DIMM0", 8L << 30, 2667, "DDR4", "Samsung", "M471A1K43CB1-CTD"),
            new MemoryModuleSummary("BANK 1/ChannelB-DIMM0", 8L << 30, 2667, "DDR4", "Samsung", "M471A1K43CB1-CTD"),
        ], summary.Memory!.Modules); // the empty slots are left out
        Assert.Equal("2075.100.3.0.3", summary.Motherboard?.BiosVersion);
        Assert.Equal(
        [
            new DriveSummary("APPLE SSD SM0032L", 28_000_000_000, "NVMe", DriveKind.Nvme),
            new DriveSummary("APPLE HDD ST2000DM001", 2_000_398_934_016, "SATA", DriveKind.Hdd),
        ], summary.Drives); // the Fusion Drive's two halves
        Assert.Equal([new DisplaySummary("Retina LCD", 5120, 2880, 60), new DisplaySummary("DELL U2723QE", 3840, 2160, 60)], summary.Displays);
        Assert.Equal(
        [
            new NetworkAdapterSummary("Ethernet (en0)", NetworkKind.Ethernet, 1_000_000_000),
            new NetworkAdapterSummary("WLAN (en1)", NetworkKind.WiFi),
            new NetworkAdapterSummary("Thunderbolt Bridge (bridge0)", NetworkKind.Virtual),
        ], summary.NetworkAdapters);
        Assert.Null(summary.Battery); // a desktop
    }

    [Fact]
    public void Nothing_that_identifies_the_mac_gets_into_the_summary()
    {
        foreach (var name in new[] { "macbook-pro-m3-pro.json", "imac-intel-2019.json" })
        {
            var summary = MacSummaryBuilder.Build(new MacSystemFacts(), SystemProfilerParser.TryParse(Fixture(name)), "Mac", Now);
            var json = JsonSerializer.Serialize(summary);
            foreach (var secret in new[] { "FAKE", "UUID", "UDID", "aa:bb:cc", "192.168.", "fd626d62", "Annas Daten", "MRX33D", "MRR12D" })
            {
                Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_summary_comes_from_sysctl_alone_when_system_profiler_fails()
    {
        var facts = new MacSystemFacts
        {
            ChipName = "VirtualApple @ 2.50GHz processor", IsAppleSilicon = true, IsTranslated = true, OsVersion = "27.0", PhysicalCores = 8, LogicalCores = 8,
            PerformanceLevels = [new("Standard", 8, 8)], MemoryBytes = 8L << 30,
        };
        var summary = MacSummaryBuilder.Build(facts, null, "Mac", Now);
        Assert.Equal(("macOS", "27.0", "arm64"), (summary.Os?.Name, summary.Os?.Version, summary.Os?.Architecture));
        Assert.Equal(("VirtualApple @ 2.50GHz processor", 8, null), (summary.Cpu?.Name, summary.Cpu?.Cores, summary.Cpu?.PerformanceCores)); // one level: no P/E split
        Assert.Equal(8L << 30, summary.Memory?.TotalBytes);
        Assert.Null(summary.Computer?.Model);
        Assert.Empty(summary.Gpus);
        Assert.Null(summary.Battery);

        // under Rosetta system_profiler names the real chip
        var rosetta = MacSummaryBuilder.Build(facts, SystemProfilerParser.TryParse(Fixture("macbook-pro-m3-pro.json")), "Mac", Now);
        Assert.Equal("Apple M3 Pro", rosetta.Cpu?.Name);
    }

    [Fact]
    public void System_profiler_runs_with_json_and_every_data_type_and_failures_give_nothing()
    {
        var calls = new List<(string File, string Arguments)>();
        ProcessRunner.ForTests = (file, arguments) =>
        {
            calls.Add((file, string.Join(' ', arguments)));
            return new ProcessResult(0, Fixture("macbook-pro-m3-pro.json"), "");
        };

        var profile = SystemProfiler.ReadProfile();
        Assert.Equal("Apple M3 Pro", profile?.Hardware?.Chip);
        Assert.Equal(("/usr/sbin/system_profiler",
            "-json SPHardwareDataType SPDisplaysDataType SPMemoryDataType SPNVMeDataType SPSerialATADataType SPPowerDataType SPNetworkDataType"), calls.Single());
        Assert.Equal(["WLAN", "Thunderbolt Bridge"], SystemProfiler.LastNetworkServices?.Select(service => service.Name));

        ProcessRunner.ForTests = (_, arguments) => new ProcessResult(0, Fixture("imac-intel-2019.json"), "");
        Assert.Equal("Ethernet", SystemProfiler.ReadNetworkServices()?[0].Name);

        ProcessRunner.ForTests = (_, _) => new ProcessResult(1, "", "system_profiler: error");
        Assert.Null(SystemProfiler.ReadProfile());
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "{ not json", "");
        Assert.Null(SystemProfiler.ReadProfile());
        ProcessRunner.ForTests = (_, _) => throw new OperationCanceledException(); // the timeout
        Assert.Null(SystemProfiler.ReadNetworkServices());
    }

    [Fact]
    public void System_profiler_values_are_read_in_every_format_macos_writes()
    {
        Assert.Equal(18L << 30, SystemProfilerParser.BinarySize("18 GB"));
        Assert.Equal(1536L << 20, SystemProfilerParser.BinarySize("1536 MB"));
        Assert.Equal(256L << 10, SystemProfilerParser.BinarySize("256 KB"));
        Assert.Null(SystemProfilerParser.BinarySize("empty"));
        Assert.Equal(500_280_000_000, SystemProfilerParser.DecimalSize("500,28 GB"));
        Assert.Equal(2_000_000_000_000, SystemProfilerParser.DecimalSize("2 TB"));
        Assert.Equal(3700, SystemProfilerParser.ClockMhz("3,7 GHz"));
        Assert.Equal(2300, SystemProfilerParser.ClockMhz("2.3 GHz"));
        Assert.Equal(2667, SystemProfilerParser.ClockMhz("2667 MHz"));
        Assert.Null(SystemProfilerParser.ClockMhz("Empty"));
        Assert.Equal((3024, 1964), SystemProfilerParser.Resolution("3024 x 1964"));
        Assert.Equal((2560, 1664), SystemProfilerParser.Resolution("2560 x 1664 Retina"));
        Assert.Equal((5120, 2880), SystemProfilerParser.Resolution("spdisplays_5120x2880Retina"));
        Assert.Null(SystemProfilerParser.Resolution("Retina"));
        Assert.Equal(120, SystemProfilerParser.RefreshHz("1512 x 982 @ 120.00Hz"));
        Assert.Equal(59.94, SystemProfilerParser.RefreshHz("1920 x 1080 @ 59,94 Hz"));
        Assert.Null(SystemProfilerParser.RefreshHz("2560 x 1664 Retina"));
        Assert.Equal(87, SystemProfilerParser.Percent("87 %"));
        Assert.Equal(87, SystemProfilerParser.Percent("87%"));
        Assert.Equal(1_000_000_000, SystemProfilerParser.NetworkSpeed("1000baseT"));
        Assert.Equal(10_000_000_000, SystemProfilerParser.NetworkSpeed("10GbaseT"));
        Assert.Equal(2_500_000_000, SystemProfilerParser.NetworkSpeed("2500Base-T"));
        Assert.Equal(100_000_000, SystemProfilerParser.NetworkSpeed("100baseTX"));
        Assert.Null(SystemProfilerParser.NetworkSpeed("autoselect"));
        Assert.Equal("Samsung", SystemProfilerParser.Manufacturer("0x80CE"));
        Assert.Equal("SK hynix", SystemProfilerParser.Manufacturer("0x80AD"));
        Assert.Equal("Hynix", SystemProfilerParser.Manufacturer("Hynix"));
        Assert.Null(SystemProfilerParser.Manufacturer("0x1234"));
        Assert.Null(SystemProfilerParser.Manufacturer("Unknown"));
        Assert.Equal("M471A1K43CB1-CTD", SystemProfilerParser.PartNumber("0x4D34373141314B34334342312D43544420202020"));
        Assert.Equal("CMSX16GX4M2A2666C18", SystemProfilerParser.PartNumber("CMSX16GX4M2A2666C18"));
        Assert.Equal("0x0102", SystemProfilerParser.PartNumber("0x0102")); // not text: as it is
        Assert.Equal("Liquid Retina XDR", SystemProfilerParser.DisplayName("Color LCD", "spdisplays_built-in-liquid-retina-xdr", isInternal: true));
        Assert.Equal("Retina LCD", SystemProfilerParser.DisplayName("Color LCD", "spdisplays_built-in_retinaLCD", isInternal: true));
        Assert.Equal("Integriertes Display", SystemProfilerParser.DisplayName("Color LCD", null, isInternal: true));
        Assert.Equal("LG HDR 4K", SystemProfilerParser.DisplayName("LG HDR 4K", null, isInternal: false));
    }

    [Fact]
    public void System_profiler_json_with_missing_or_odd_sections_is_read_as_far_as_it_goes()
    {
        Assert.Null(SystemProfilerParser.TryParse(""));
        Assert.Null(SystemProfilerParser.TryParse("[]"));
        Assert.Null(SystemProfilerParser.TryParse("{ \"SPHardwareDataType\": "));
        var empty = SystemProfilerParser.TryParse("{}");
        Assert.NotNull(empty);
        Assert.Equal((null, null, null), (empty.Hardware, empty.Memory, empty.Power));
        Assert.Empty(empty.Gpus);
        Assert.Empty(empty.Drives);
        Assert.Empty(empty.Network);

        var odd = SystemProfilerParser.TryParse("""
            {
              "SPHardwareDataType": [ { "chip_type": "Apple M4", "number_processors": "proc 10:4:6", "physical_memory": 16 } ],
              "SPDisplaysDataType": "unexpected",
              "SPMemoryDataType": [ ],
              "SPNVMeDataType": [ { "_items": [ { "_name": "Optical", "device_model": "No size" } ] } ],
              "SPPowerDataType": [ { "_name": "sppower_information" } ],
              "SPNetworkDataType": [ { "_name": "", "interface": "en9" }, { "_name": "VPN (WireGuard)", "interface": "utun4", "type": "VPN" } ],
            }
            """);
        Assert.NotNull(odd);
        Assert.Equal(("Apple M4", null), (odd.Hardware?.Chip, odd.Hardware?.Processors)); // the text in number_processors is not a core count
        Assert.Empty(odd.Gpus);
        Assert.Null(odd.Memory);
        Assert.Empty(odd.Drives); // a drive without a size is no drive (optical)
        Assert.Null(odd.Power);
        var vpn = Assert.Single(odd.Network);
        Assert.Equal(NetworkKind.Virtual, MacSummaryBuilder.KindOf(vpn));
    }

    [Fact]
    public void Mac_names_models_features_and_network_kinds()
    {
        Assert.Equal("macOS Sequoia", MacSummaryBuilder.MacOsName("15.5"));
        Assert.Equal("macOS Sonoma", MacSummaryBuilder.MacOsName("14.7.1"));
        Assert.Equal("macOS Tahoe", MacSummaryBuilder.MacOsName("26.1"));
        Assert.Equal("macOS", MacSummaryBuilder.MacOsName("27.0"));
        Assert.Equal("macOS", MacSummaryBuilder.MacOsName(""));
        Assert.Equal("MacBook Air (Mac14,2)", MacSummaryBuilder.ModelText("MacBook Air", "Mac14,2"));
        Assert.Equal("Mac14,2", MacSummaryBuilder.ModelText(null, "Mac14,2"));
        Assert.Null(MacSummaryBuilder.ModelText(" ", null));
        Assert.Equal(["AVX-512", "NEON", "SME"], MacSummaryBuilder.CpuFeatures(["FEAT_SME", "neon", "AVX512F"]));
        Assert.Equal(NetworkKind.WiFi, MacSummaryBuilder.KindOf(new MacNetworkService("Wi-Fi", "en0", "AirPort", true, 0, null)));
        Assert.Equal(NetworkKind.Ethernet, MacSummaryBuilder.KindOf(new MacNetworkService("Ethernet", "en0", "Ethernet", true, 0, null)));
        Assert.Equal(NetworkKind.Bluetooth, MacSummaryBuilder.KindOf(new MacNetworkService("Bluetooth-PAN", "en3", "Bluetooth", false, 3, null)));
        Assert.Equal(NetworkKind.Other, MacSummaryBuilder.KindOf(new MacNetworkService("iPhone USB", "en8", "Modem", false, 4, null)));
    }

    // ---- The real source: only on macOS -----------------------------------------------------------------------------------

    [Fact]
    public void The_macos_source_discovers_and_polls_this_mac_without_throwing()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var source = MacSensors.Create();
        var catalog = source.Discover();
        var first = new Dictionary<string, double>();
        source.Poll(first);
        Thread.Sleep(300);
        var second = new Dictionary<string, double>();
        source.Poll(second);
        var third = new Dictionary<string, double>();
        source.Discover();
        source.Poll(third); // right after a new discovery: the loads of the last full window, not over a few milliseconds
        var areas = string.Join(", ", catalog.Sensors.GroupBy(sensor => sensor.Key.Split('/')[0]).Select(group => $"{group.Key} {group.Count()}"));
        _output.WriteLine($"{source.Status.State}: {source.Status.Message} – {catalog.Sensors.Count} sensors ({areas}), {second.Count} values");

        Assert.Equal(catalog.Sensors.Count == 0, source.Status.State == SourceState.Unavailable); // never Full with zero sensors
        Assert.Contains(catalog.Sensors, sensor => sensor.Key == "mach/cpu/load/total"); // Mach works everywhere, also in a VM
        Assert.True(second.ContainsKey("mach/cpu/load/total"));
        Assert.True(third.ContainsKey("mach/cpu/load/total"));
        Assert.All(second, pair =>
        {
            Assert.NotNull(catalog.Find(pair.Key));
            Assert.True(double.IsFinite(pair.Value), pair.Key);
        });
        Assert.All(catalog.Sensors, sensor => Assert.NotNull(catalog.FindHardware(sensor.HardwareKey)));
        Assert.All(catalog.Sensors.Where(sensor => sensor.Role != SensorRole.None).GroupBy(sensor => sensor.Role), group => Assert.Single(group));
        Assert.Equal(catalog.Sensors.Count, catalog.Sensors.Select(sensor => sensor.Key).Distinct().Count());

        // the summary without system_profiler (the tests run no program): what sysctl tells
        var summary = MacSystemInfo.Read();
        Assert.StartsWith("macOS", summary?.Os?.Name, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(summary?.Cpu?.Name));
        Assert.True(summary?.Memory?.TotalBytes > 0);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------

    private static void Near(double expected, double? actual, double tolerance = 1e-6) =>
        Assert.True(actual is { } value && Math.Abs(value - expected) <= tolerance, $"expected {expected}, got {actual}");

    private static (string? Name, char? CoreKind) Named(SmcKeyDescription? description) => (description?.Name, description?.CoreKind);

    private static (SmcQuantity? Quantity, SmcGroup? Group) Quantity(SmcKeyDescription? description) => (description?.Quantity, description?.Group);

    private static void Add(MacCatalogBuilder builder, string key, string hardwareKey, SensorKind kind) => builder.AddSensor(key, hardwareKey, key, kind);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(Repository.Root, "tests", "ThixSense.Tests", "Fixtures", "mac", name));

    private static byte[] DvfsTable(params ulong[] frequencies)
    {
        var data = new byte[frequencies.Length * 8];
        for (var index = 0; index < frequencies.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(index * 8), (uint)frequencies[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(index * 8 + 4), 800_000); // the voltage (µV) is not used
        }

        return data;
    }

    private static byte[] IfMibData(string name, uint flags, byte type, ulong received, ulong sent, ulong baudRate)
    {
        var data = new byte[NetworkCounters.DataOffset + 128];
        Encoding.ASCII.GetBytes(name).CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), flags);
        data[NetworkCounters.DataOffset] = type;
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(NetworkCounters.DataOffset + 16), baudRate);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(NetworkCounters.DataOffset + 64), received);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(NetworkCounters.DataOffset + 72), sent);
        return data;
    }
}
