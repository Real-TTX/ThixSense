using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The DVFS frequency tables (MHz) of an Apple Silicon chip from the IORegistry node "pmgr" (M1–M5; M6 moved them to "pmgr-child"): the E cluster
/// in voltage-states1-sram, the P cluster in voltage-states5-sram (M1–M4; M5 and later name their tables in "acc-clusters"), the GPU in
/// voltage-states9 (entry 0 = OFF). The keys without "-sram" exist but hold zeros. A table is in the order of the active states of its IOReport
/// channels. Null on Intel and in a VM (no pmgr node).
/// </summary>
internal sealed record SocFrequencyTables(double[] EfficiencyMhz, double[] PerformanceMhz, double[] GpuMhz)
{
    /// <summary>Reads the tables of the first pmgr node that has them, or null.</summary>
    [SupportedOSPlatform("macos")]
    public static SocFrequencyTables? Read()
    {
        SocFrequencyTables? found = null;
        IORegistry.ForEachService("AppleARMIODevice", entry =>
        {
            if (found is not null || IORegistry.Name(entry) is not ("pmgr" or "pmgr-child"))
            {
                return;
            }

            var properties = IORegistry.CopyProperties(entry);
            try
            {
                found = FromProperties(key => CoreFoundation.GetBytes(properties, key));
            }
            finally
            {
                CoreFoundation.Release(properties);
            }
        });

        return found;
    }

    /// <summary>The tables from the properties of a pmgr node (<paramref name="property"/>: key → CFData bytes or null), or null when it has none.</summary>
    public static SocFrequencyTables? FromProperties(Func<string, byte[]?> property)
    {
        var clusters = property("acc-clusters") is { } accClusters ? MacSensorMath.ParseAccClusters(accClusters) : null;
        var efficiency = Table(property, "voltage-states1-sram", clusters?.SecondTierKey);
        var performance = Table(property, "voltage-states5-sram", clusters?.TopTierKey);
        var gpu = Table(property, "voltage-states9", null);
        return efficiency.Length > 0 || performance.Length > 0 || gpu.Length > 0 ? new SocFrequencyTables(efficiency, performance, gpu) : null;
    }

    private static double[] Table(Func<string, byte[]?> property, string key, string? fallbackKey)
    {
        var data = property(key);
        if ((data is null || data.Length < 8) && fallbackKey is not null)
        {
            data = property(fallbackKey);
        }

        var table = data is null ? [] : MacSensorMath.ParseDvfsTable(data);
        return table.Any(value => value > 0) ? table : [];
    }
}

/// <summary>What one IOReport interval says (null = not available on this Mac or in this interval).</summary>
/// <param name="ClusterClockMhz">'E', 'P', 'M' → the mean clock of the cluster's cores (at least its lowest table entry).</param>
/// <param name="GpuActivePercent">The share of the interval the GPU was not off.</param>
internal sealed record SocMetrics(double? CpuPower, double? GpuPower, double? AnePower, double? DramPower,
    IReadOnlyDictionary<char, double> ClusterClockMhz, double? GpuClockMhz, double? GpuActivePercent);

/// <summary>
/// Interprets an IOReport interval (pure). Power = Σ energy delta of the matching "Energy Model" channels ÷ seconds: "CPU Energy" (on Ultra chips
/// "DIE_n_CPU Energy": every channel that ends so), "GPU Energy", "ANE…", "DRAM…". Clocks from the residencies of "CPU Core Performance States"
/// (channel names with "ECPU" → the E table, "PCPU" → the P table, "MCPU" → the middle tier of M5 Pro/Max and M6) and of "GPU Performance States"
/// channel "GPUPH" (the GPU table without its OFF entry). A cluster clock = the mean of its cores, at least the lowest table entry.
/// </summary>
internal static class SocMetricsReader
{
    public static SocMetrics Interpret(IOReportInterval interval, SocFrequencyTables? tables)
    {
        double? cpu = null, gpu = null, ane = null, dram = null, gpuClock = null, gpuActive = null;
        var tierClocks = new Dictionary<char, List<double>>();
        var hasEfficiencyChannels = interval.Channels.Any(channel => channel.Group == "CPU Stats" && channel.Name.Contains("ECPU", StringComparison.Ordinal));
        foreach (var channel in interval.Channels)
        {
            if (channel.Group == "Energy Model")
            {
                if (channel.Integer is not { } energy || MacSensorMath.EnergyToWatts(energy, channel.Unit, interval.Seconds) is not { } watts)
                {
                    continue;
                }

                if (channel.Name == "GPU Energy")
                {
                    gpu = (gpu ?? 0) + watts;
                }
                else if (channel.Name.EndsWith("CPU Energy", StringComparison.Ordinal))
                {
                    cpu = (cpu ?? 0) + watts;
                }
                else if (channel.Name.StartsWith("ANE", StringComparison.Ordinal))
                {
                    ane = (ane ?? 0) + watts;
                }
                else if (channel.Name.StartsWith("DRAM", StringComparison.Ordinal))
                {
                    dram = (dram ?? 0) + watts;
                }

                continue;
            }

            if (tables is null || channel.States is not { } states)
            {
                continue;
            }

            if (channel.Group == "CPU Stats" && channel.SubGroup == "CPU Core Performance States" && TierOf(channel.Name) is { } tier)
            {
                var table = tier == 'E' || (tier == 'M' && !hasEfficiencyChannels) ? tables.EfficiencyMhz : tables.PerformanceMhz;
                if (MacSensorMath.AverageFrequency(states, table) is not { } core)
                {
                    continue;
                }

                if (!tierClocks.TryGetValue(tier, out var clocks))
                {
                    clocks = [];
                    tierClocks[tier] = clocks;
                }

                clocks.Add(Math.Max(core.FrequencyMhz, table[0]));
                continue;
            }

            if (channel.Group == "GPU Stats" && channel.SubGroup == "GPU Performance States" && channel.Name == "GPUPH" && tables.GpuMhz.Length > 1
                && MacSensorMath.AverageFrequency(states, tables.GpuMhz[1..]) is { } gpuState)
            {
                gpuClock = gpuState.FrequencyMhz;
                gpuActive = gpuState.ActiveRatio * 100;
            }
        }

        var clusterClocks = tierClocks.ToDictionary(pair => pair.Key, pair => pair.Value.Average());
        return new SocMetrics(cpu, gpu, ane, dram, clusterClocks, gpuClock, gpuActive);
    }

    /// <summary>'E' (ECPU), 'M' (MCPU), 'P' (PCPU) from a channel name ("ECPU2", "PCPU1_CPU3", "DIE_1_PCPU0", "PACC0_MCPU1"), or null.</summary>
    public static char? TierOf(string channel)
    {
        if (channel.Contains("ECPU", StringComparison.Ordinal))
        {
            return 'E';
        }

        if (channel.Contains("MCPU", StringComparison.Ordinal))
        {
            return 'M';
        }

        return channel.Contains("PCPU", StringComparison.Ordinal) ? 'P' : null;
    }
}
