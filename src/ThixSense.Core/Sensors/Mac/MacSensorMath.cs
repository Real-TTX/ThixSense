using System.Buffers.Binary;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The ticks of one logical CPU since boot (user, system, idle, nice): 32-bit counters that wrap.</summary>
internal readonly record struct CoreTicks(uint User, uint System, uint Idle, uint Nice);

/// <summary>Memory in bytes, computed as Activity Monitor does.</summary>
/// <param name="AppMemory">internal (anonymous) pages − purgeable pages.</param>
/// <param name="Wired">wired pages.</param>
/// <param name="Compressed">the pages the compressor occupies.</param>
/// <param name="CachedFiles">file-backed (external) pages + purgeable pages.</param>
/// <param name="Used">App + Wired + Compressed ("Belegter Speicher").</param>
/// <param name="PressurePercent">100 − kern.memorystatus_level (the free memory in %), as Activity Monitor shows the pressure.</param>
internal readonly record struct MemoryUsage(ulong Total, ulong AppMemory, ulong Wired, ulong Compressed, ulong CachedFiles, ulong Used, ulong Available,
    ulong SwapUsed, ulong SwapTotal, int? PressurePercent);

/// <summary>The pure calculations of the macOS source (no native call: tested on Windows and macOS alike).</summary>
internal static class MacSensorMath
{
    /// <summary>The highest rate a byte counter can plausibly grow (1 TB/s): a larger step back is a reset, not a wrap.</summary>
    public const double MaximumBytesPerSecond = 1e12;

    /// <summary>
    /// The size of the rev1 part of vm_statistics64 (HOST_VM_INFO64_REV1_COUNT = 38 natural_t = 152 bytes). Newer macOS versions grew the struct:
    /// asking for rev1 gets exactly these fields.
    /// </summary>
    public const int VmStatisticsRev1Bytes = 152;

    /// <summary>The shortest window counter rates are computed over (the hub polls every 250 ms at the most often).</summary>
    public const double MinimumWindowSeconds = 0.1;

    /// <summary>A longer gap between two ticks on the clock that counts the sleep (or a stalled hub) starts new baselines.</summary>
    public const double SleepGapSeconds = 30;

    /// <summary>
    /// What a poll does with counters read <paramref name="seconds"/> after the baseline: a new baseline (none yet, after a sleep, a clock that
    /// went back), keep the baseline and repeat the last rates (shorter than <see cref="MinimumWindowSeconds"/>), or rates over the window.
    /// </summary>
    public static CounterWindowKind ClassifyWindow(bool hasBaseline, double seconds, bool afterSleep)
    {
        if (!hasBaseline || afterSleep || !double.IsFinite(seconds) || seconds < 0)
        {
            return CounterWindowKind.Baseline;
        }

        return seconds < MinimumWindowSeconds ? CounterWindowKind.TooShort : CounterWindowKind.Full;
    }

    /// <summary>
    /// The Mac slept (or the hub stalled) between two ticks: the gap on the clock that keeps counting while the Mac sleeps (CLOCK_MONOTONIC_RAW)
    /// is longer than <see cref="SleepGapSeconds"/>. Stopwatch cannot tell: on macOS it is CLOCK_UPTIME_RAW, which stops during sleep.
    /// </summary>
    public static bool IsAfterSleep(ulong previousNanoseconds, ulong currentNanoseconds) =>
        previousNanoseconds != 0 && currentNanoseconds > previousNanoseconds && (currentNanoseconds - previousNanoseconds) / 1e9 > SleepGapSeconds;

    /// <summary>Load in % per logical CPU and in total from two tick snapshots (32-bit counters that wrap: unsigned subtraction). NaN for a CPU
    /// without any tick in between (polled too quickly).</summary>
    public static (double[] PerCore, double Total) CpuLoad(IReadOnlyList<CoreTicks> previous, IReadOnlyList<CoreTicks> current)
    {
        var count = Math.Min(previous.Count, current.Count);
        var perCore = new double[count];
        double busyTotal = 0, allTotal = 0;
        for (var core = 0; core < count; core++)
        {
            var before = previous[core];
            var now = current[core];
            double busy = unchecked(now.User - before.User) + (double)unchecked(now.System - before.System) + unchecked(now.Nice - before.Nice);
            var all = busy + unchecked(now.Idle - before.Idle);
            perCore[core] = all > 0 ? busy * 100 / all : double.NaN;
            busyTotal += busy;
            allTotal += all;
        }

        return (perCore, allTotal > 0 ? busyTotal * 100 / allTotal : double.NaN);
    }

    /// <summary>
    /// Watts from an IOReport energy delta in "mJ", "uJ" (or "µJ") or "nJ" over <paramref name="seconds"/>. Null for another unit, a negative
    /// delta (IOReport's invalid-value sentinel, a reset) or an interval that is not positive.
    /// </summary>
    public static double? EnergyToWatts(long energy, string unit, double seconds)
    {
        if (seconds <= 0 || energy < 0)
        {
            return null;
        }

        double? joules = unit.Trim() switch
        {
            "mJ" => energy / 1e3,
            "uJ" or "µJ" => energy / 1e6,
            "nJ" => energy / 1e9,
            _ => null,
        };
        return joules / seconds;
    }

    /// <summary>
    /// The power of an IOReport counter after the guards against macOS 27 (macmon, "Power sources and macOS 27"): the CPU, ANE and DRAM counters of
    /// the "Energy Model" stop updating without Apple's private entitlement. A frozen counter reads 0 and later catches up in one spike. So a value
    /// is left out (null) when it is 0 while the CPU is busy (&gt; 10 %) on macOS 27 or later (<paramref name="mayFreeze"/> counters only), or when
    /// it is above 10 × the system power + 100 W. No value is better than a wrong one.
    /// </summary>
    public static double? FilterPower(double? watts, bool mayFreeze, double? systemPower, double cpuLoadPercent, int osMajorVersion)
    {
        if (watts is not { } value || !double.IsFinite(value) || value < 0)
        {
            return null;
        }

        if (systemPower is { } limit && limit > 0 && value > 10 * limit + 100)
        {
            return null;
        }

        if (mayFreeze && osMajorVersion >= 27 && value == 0 && cpuLoadPercent > 10)
        {
            return null;
        }

        return value;
    }

    /// <summary>
    /// The average frequency (MHz) while active and the active ratio (0..1) from the state residencies of a "CPU Core Performance States" or
    /// "GPU Performance States" channel and the DVFS table of its cluster. Layout: [IDLE, f0, f1, …] or [DOWN, IDLE, f0, …] for CPU cores,
    /// [OFF, P1, …] for the GPU: the state i after the idle ones runs at table[i]. Null when the table does not fit the channel (fewer states than
    /// frequencies: it belongs to another cluster) – never an index out of range. Idle the whole interval: the lowest clock.
    /// </summary>
    public static (double FrequencyMhz, double ActiveRatio)? AverageFrequency(IReadOnlyList<(string Name, long Residency)> states,
        IReadOnlyList<double> tableMhz)
    {
        if (tableMhz.Count == 0)
        {
            return null;
        }

        var offset = 0;
        while (offset < states.Count && states[offset].Name.Trim() is "IDLE" or "DOWN" or "OFF")
        {
            offset++;
        }

        if (states.Count - offset < tableMhz.Count)
        {
            return null;
        }

        double active = 0, total = 0, weighted = 0;
        foreach (var state in states)
        {
            total += Math.Max(0, state.Residency);
        }

        for (var index = 0; index < tableMhz.Count; index++)
        {
            var residency = Math.Max(0, states[offset + index].Residency);
            active += residency;
            weighted += residency * tableMhz[index];
        }

        if (active <= 0)
        {
            return (tableMhz[0], 0);
        }

        return (weighted / active, total > 0 ? active / total : 0);
    }

    /// <summary>
    /// A DVFS table of the IORegistry node "pmgr" (voltage-states1-sram, voltage-states5-sram, voltage-states9 …): pairs of little-endian UInt32
    /// (frequency, voltage). Returns the frequencies in MHz, scaled by magnitude: Hz on M1–M3 and for the GPU (÷ 1e6), kHz on the CPU tables of
    /// M4 and later (÷ 1e3: 4.5 GHz in Hz does not fit a UInt32). Zero entries stay (the GPU table's first entry is its OFF state).
    /// </summary>
    public static double[] ParseDvfsTable(ReadOnlySpan<byte> data)
    {
        var raw = new uint[data.Length / 8];
        for (var index = 0; index < raw.Length; index++)
        {
            raw[index] = BinaryPrimitives.ReadUInt32LittleEndian(data[(index * 8)..]);
        }

        var maximum = raw.Length == 0 ? 0 : raw.Max();
        var divisor = maximum switch
        {
            >= 20_000_000 => 1e6, // Hz (real tables start at about 300 MHz)
            >= 20_000 => 1e3,     // kHz
            _ => 1.0,             // already MHz
        };
        return [.. raw.Select(value => value / divisor)];
    }

    /// <summary>
    /// M5 and later: "acc-clusters" of the pmgr node names the DVFS table of each CPU cluster: 8-byte entries, byte 0 = the N of
    /// "voltage-statesN-sram", byte 1 = the tier (higher = faster). Returns the keys of the two fastest tiers – the second one stands in for
    /// the efficiency table (M5 Pro/Max: MCPU) and the fastest one for the performance table (PCPU) when the M1–M4 keys are missing.
    /// </summary>
    public static (string SecondTierKey, string TopTierKey)? ParseAccClusters(ReadOnlySpan<byte> data)
    {
        var clusters = new List<(byte Tier, string Key)>();
        for (var offset = 0; offset + 8 <= data.Length; offset += 8)
        {
            clusters.Add((data[offset + 1], $"voltage-states{data[offset]}-sram"));
        }

        if (clusters.Count < 2)
        {
            return null;
        }

        var ordered = clusters.OrderBy(cluster => cluster.Tier).ToList();
        return (ordered[^2].Key, ordered[^1].Key);
    }

    /// <summary>
    /// Units per second between two readings of a counter of <paramref name="counterBits"/> bits, over the real elapsed
    /// <paramref name="seconds"/>. A counter that went back wrapped when the step modulo 2^bits is plausible (at most
    /// <paramref name="maximumPerSecond"/>); otherwise it was reset (an interface or a disk came back) and the rate is unknown: null.
    /// </summary>
    public static double? Rate(ulong previous, ulong current, double seconds, int counterBits = 64, double maximumPerSecond = MaximumBytesPerSecond)
    {
        if (seconds <= 0 || !double.IsFinite(seconds))
        {
            return null;
        }

        if (current >= previous)
        {
            return (current - previous) / seconds;
        }

        var mask = counterBits >= 64 ? ulong.MaxValue : (1UL << counterBits) - 1;
        var step = unchecked(current - previous) & mask;
        var rate = step / seconds;
        return rate <= maximumPerSecond ? rate : null;
    }

    /// <summary>
    /// Memory as Activity Monitor shows it, from the rev1 part of vm_statistics64 (host_statistics64 HOST_VM_INFO64; counts in KERNEL pages of
    /// <paramref name="pageSize"/> bytes – 16 KiB on Apple Silicon, also for an x64 process under Rosetta). Offsets: wire_count 12,
    /// purgeable_count 88, compressor_page_count 128, external_page_count 136, internal_page_count 140. Used = App (internal − purgeable) + Wired +
    /// Compressed; cached files = external + purgeable. Null when the buffer is too short or the total unknown.
    /// </summary>
    public static MemoryUsage? Memory(ReadOnlySpan<byte> vmStatistics, ulong pageSize, ulong totalBytes, SwapUsage? swap, long? memoryStatusLevel)
    {
        if (vmStatistics.Length < VmStatisticsRev1Bytes || pageSize == 0 || totalBytes == 0)
        {
            return null;
        }

        var wired = Pages(vmStatistics, 12, pageSize);
        var purgeable = Pages(vmStatistics, 88, pageSize);
        var compressed = Pages(vmStatistics, 128, pageSize);
        var external = Pages(vmStatistics, 136, pageSize);
        var anonymous = Pages(vmStatistics, 140, pageSize);
        var appMemory = anonymous > purgeable ? anonymous - purgeable : 0;
        var used = Math.Min(totalBytes, appMemory + wired + compressed);
        int? pressure = memoryStatusLevel is >= 0 and <= 100 ? 100 - (int)memoryStatusLevel.Value : null;
        return new MemoryUsage(totalBytes, appMemory, wired, compressed, external + purgeable, used, totalBytes - used, swap?.Used ?? 0,
            swap?.Total ?? 0, pressure);
    }

    /// <summary>A natural_t page count of vm_statistics64 in bytes.</summary>
    private static ulong Pages(ReadOnlySpan<byte> vmStatistics, int offset, ulong pageSize) =>
        BinaryPrimitives.ReadUInt32LittleEndian(vmStatistics[offset..]) * pageSize;
}
