using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// Mach host statistics: the ticks of every logical CPU (host_processor_info) and the memory (host_statistics64 HOST_VM_INFO64). No rights. The
/// host port is taken once: mach_host_self() returns a new send right on every call (exelban/stats leaked ports that way).
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class MachCounters
{
    private const int ProcessorCpuLoadInfo = 2; // PROCESSOR_CPU_LOAD_INFO
    private const int HostVmInfo64 = 4;         // HOST_VM_INFO64

    private static readonly Lazy<uint> HostPort = new(() => MacNative.mach_host_self());

    /// <summary>The ticks of every logical CPU in cpuN order, or null.</summary>
    public static CoreTicks[]? ReadCoreTicks()
    {
        uint processorCount;
        int* info;
        uint infoCount;
        if (MacNative.host_processor_info(HostPort.Value, ProcessorCpuLoadInfo, &processorCount, &info, &infoCount) != MacNative.Success || info == null)
        {
            return null;
        }

        try
        {
            var count = (int)Math.Min(processorCount, infoCount / 4);
            var ticks = new CoreTicks[count];
            var values = (uint*)info;
            for (var core = 0; core < count; core++)
            {
                var offset = core * 4; // CPU_STATE_USER 0, SYSTEM 1, IDLE 2, NICE 3
                ticks[core] = new CoreTicks(values[offset], values[offset + 1], values[offset + 2], values[offset + 3]);
            }

            return ticks;
        }
        finally
        {
            // the kernel put the array into this address space: it is given back on every call, or every poll leaks it
            MacNative.vm_deallocate(MacNative.mach_task_self(), (nuint)info, infoCount * (nuint)sizeof(int));
        }
    }

    /// <summary>The memory as Activity Monitor shows it (<see cref="MacSensorMath.Memory"/>), or null.</summary>
    public static MemoryUsage? ReadMemory()
    {
        // larger than any revision: the kernel fills only what count asks for (rev1, 38 natural_t)
        var buffer = stackalloc int[64];
        var count = (uint)(MacSensorMath.VmStatisticsRev1Bytes / sizeof(int));
        if (MacNative.host_statistics64(HostPort.Value, HostVmInfo64, buffer, &count) != MacNative.Success)
        {
            return null;
        }

        nuint kernelPageSize;
        if (MacNative.host_page_size(HostPort.Value, &kernelPageSize) != MacNative.Success || kernelPageSize == 0)
        {
            kernelPageSize = (nuint)(Sysctl.GetInteger("hw.pagesize") ?? 4096);
        }

        var statistics = new ReadOnlySpan<byte>(buffer, (int)Math.Min(count * sizeof(int), 64 * sizeof(int)));
        return MacSensorMath.Memory(statistics, kernelPageSize, (ulong)(Sysctl.GetInteger("hw.memsize") ?? 0), Sysctl.GetStruct<SwapUsage>("vm.swapusage"),
            Sysctl.GetInteger("kern.memorystatus_level"));
    }
}
