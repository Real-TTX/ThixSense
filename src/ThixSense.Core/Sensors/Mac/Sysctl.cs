using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// sysctlbyname readers (no rights needed). Integers come as 4 or 8 bytes depending on the name (hw.memsize 8, hw.ncpu 4, hw.pagesize 8 on
/// current macOS): <see cref="GetInteger"/> accepts both. Missing names (hw.perflevel1.* on Intel, sysctl.proc_translated on Intel Macs) are
/// null. Names used: hw.memsize, hw.physicalcpu, hw.logicalcpu, hw.nperflevels, hw.perflevelN.(physicalcpu | logicalcpu | name | l1dcachesize |
/// l2cachesize), hw.cpufrequency (+ _max; Intel only, Hz), hw.l1dcachesize, hw.l2cachesize, hw.l3cachesize, machdep.cpu.brand_string,
/// machdep.cpu.features, machdep.cpu.leaf7_features, hw.optional.*, hw.model, kern.osproductversion, kern.osversion, kern.boottime,
/// vm.swapusage, kern.memorystatus_level, sysctl.proc_translated, kern.hv_vmm_present.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class Sysctl
{
    public static byte[]? GetBytes(string name)
    {
        nuint length = 0;
        if (MacNative.sysctlbyname(name, null, &length, null, 0) != 0 || length == 0 || length > 1 << 20)
        {
            return null;
        }

        var buffer = new byte[(int)length];
        fixed (byte* pointer = buffer)
        {
            if (MacNative.sysctlbyname(name, pointer, &length, null, 0) != 0)
            {
                return null;
            }
        }

        return length == (nuint)buffer.Length ? buffer : buffer[..(int)Math.Min(length, (nuint)buffer.Length)];
    }

    public static string? GetString(string name)
    {
        var bytes = GetBytes(name);
        if (bytes is null)
        {
            return null;
        }

        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    public static long? GetInteger(string name)
    {
        long value = 0;
        var length = (nuint)sizeof(long);
        if (MacNative.sysctlbyname(name, &value, &length, null, 0) != 0)
        {
            return null;
        }

        return length switch
        {
            4 => (int)value, // little-endian: the low 4 bytes hold the int, the rest stayed 0
            8 => value,
            _ => null,
        };
    }

    /// <summary>A fixed-size struct (xsw_usage …), or null.</summary>
    public static T? GetStruct<T>(string name)
        where T : unmanaged
    {
        T value = default;
        var length = (nuint)sizeof(T);
        if (MacNative.sysctlbyname(name, &value, &length, null, 0) != 0 || length != (nuint)sizeof(T))
        {
            return null;
        }

        return value;
    }

    /// <summary>kern.boottime: struct timeval { long tv_sec; int tv_usec; } = 16 bytes on 64-bit.</summary>
    public static DateTimeOffset? BootTime()
    {
        var bytes = GetBytes("kern.boottime");
        if (bytes is null || bytes.Length < 12)
        {
            return null;
        }

        var seconds = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        var microseconds = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        if (seconds <= 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(microseconds * 10L);
    }
}

/// <summary>struct xsw_usage (sys/sysctl.h): vm.swapusage, 32 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SwapUsage
{
    public ulong Total;
    public ulong Available;
    public ulong Used;
    public uint PageSize;
    public int Encrypted;
}
