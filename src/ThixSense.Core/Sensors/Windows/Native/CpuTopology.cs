using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Windows.Native;

/// <summary>A physical core: its processor group, the number of its first logical processor in that group, its threads, its efficiency class.</summary>
internal sealed record CpuCore(int Group, int FirstProcessor, int Threads, int EfficiencyClass)
{
    /// <summary>The instance name of its first logical processor in the counters "Processor Information" ("0,5").</summary>
    public string CounterInstance => $"{Group},{FirstProcessor}";

    /// <summary>Its logical processors: processor group and number within the group, in order.</summary>
    public IReadOnlyList<(int Group, int Number)> Processors { get; init; } = [];
}

/// <summary>A cache of the processor: level, "Data" / "Instruction" / "Unified", size.</summary>
internal sealed record CpuCache(int Level, string Type, long SizeBytes);

/// <summary>Packages, cores (in Windows' order – the order of LibreHardwareMonitor's "Core #n") and caches of this computer.</summary>
internal sealed record CpuTopologyInfo(int Packages, IReadOnlyList<CpuCore> Cores, IReadOnlyList<CpuCache> Caches)
{
    public int Threads => Cores.Sum(core => core.Threads);

    /// <summary>Hybrid processors (Intel P/E cores): more than one efficiency class – the higher class are the performance cores.</summary>
    public bool IsHybrid => Cores.Select(core => core.EfficiencyClass).Distinct().Count() > 1;

    public int PerformanceCores => IsHybrid ? Cores.Count(core => core.EfficiencyClass == Cores.Max(other => other.EfficiencyClass)) : Cores.Count;

    public int EfficiencyCores => Cores.Count - PerformanceCores;

    /// <summary>The total size of the caches of one level (and type: null = every type of that level) in KB.</summary>
    public int CacheKb(int level, string? type = null) =>
        (int)(Caches.Where(cache => cache.Level == level && (type is null || cache.Type == type)).Sum(cache => cache.SizeBytes) / 1024);

    /// <summary>
    /// Every logical processor by its number (the processor groups one after another, as LibreHardwareMonitor counts its threads) with its core
    /// (1-based, Windows' order) and its thread on that core.
    /// </summary>
    public IReadOnlyDictionary<int, LogicalProcessor> LogicalProcessors()
    {
        var groupSizes = Cores.SelectMany(core => core.Processors)
            .GroupBy(processor => processor.Group)
            .ToDictionary(group => group.Key, group => group.Max(processor => processor.Number) + 1);
        var groupStarts = new Dictionary<int, int>();
        var start = 0;
        foreach (var group in groupSizes.Keys.Order())
        {
            groupStarts[group] = start;
            start += groupSizes[group];
        }

        var processors = new Dictionary<int, LogicalProcessor>();
        for (var core = 0; core < Cores.Count; core++)
        {
            var threads = Cores[core].Processors;
            for (var thread = 0; thread < threads.Count; thread++)
            {
                processors[groupStarts[threads[thread].Group] + threads[thread].Number] = new LogicalProcessor(core + 1, thread + 1, threads.Count);
            }
        }

        return processors;
    }
}

/// <summary>GetLogicalProcessorInformationEx(RelationAll) – no rights needed.</summary>
[SupportedOSPlatform("windows")]
internal static class CpuTopology
{
    public static CpuTopologyInfo? Read() => WindowsNative.LogicalProcessorInformation() is { } buffer ? Parse(buffer) : null;

    /// <summary>
    /// Parses the entries: SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX = Relationship @0, Size @4, the relationship @8. A core
    /// (RelationProcessorCore 0): EfficiencyClass @9, GroupCount @30, GROUP_AFFINITY[] @32 (Mask 8 bytes, Group 2 bytes, 16 bytes each). A
    /// cache (RelationCache 2): Level @8, CacheSize @12, Type @16 (0 unified, 1 instruction, 2 data). A package: RelationProcessorPackage 3.
    /// </summary>
    public static CpuTopologyInfo Parse(ReadOnlySpan<byte> buffer)
    {
        var packages = 0;
        var cores = new List<CpuCore>();
        var caches = new List<CpuCache>();
        for (var offset = 0; offset + 8 <= buffer.Length;)
        {
            var entry = buffer[offset..];
            var relationship = BinaryPrimitives.ReadInt32LittleEndian(entry);
            var size = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
            if (size <= 0 || offset + size > buffer.Length)
            {
                break;
            }

            switch (relationship)
            {
                case 0 when size >= 48:
                    cores.Add(ParseCore(entry[..size]));
                    break;
                case 2 when size >= 20:
                    var type = BinaryPrimitives.ReadInt32LittleEndian(entry[16..]) switch { 0 => "Unified", 1 => "Instruction", 2 => "Data", _ => "Trace" };
                    caches.Add(new CpuCache(entry[8], type, BinaryPrimitives.ReadUInt32LittleEndian(entry[12..])));
                    break;
                case 3:
                    packages++;
                    break;
            }

            offset += size;
        }

        return new CpuTopologyInfo(Math.Max(packages, 1), cores, caches);
    }

    private static CpuCore ParseCore(ReadOnlySpan<byte> entry)
    {
        var efficiencyClass = entry[9];
        var groupCount = BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]);
        var processors = new List<(int Group, int Number)>();
        for (var index = 0; index < groupCount && 32 + index * 16 + 16 <= entry.Length; index++)
        {
            var affinity = entry[(32 + index * 16)..];
            var mask = BinaryPrimitives.ReadUInt64LittleEndian(affinity);
            var group = (int)BinaryPrimitives.ReadUInt16LittleEndian(affinity[8..]);
            for (var bits = mask; bits != 0; bits &= bits - 1)
            {
                processors.Add((group, BitOperations.TrailingZeroCount(bits)));
            }
        }

        var first = processors.Count > 0 ? processors[0] : (Group: 0, Number: 0);
        return new CpuCore(first.Group, first.Number, Math.Max(processors.Count, 1), efficiencyClass) { Processors = processors };
    }
}
