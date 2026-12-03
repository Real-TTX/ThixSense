using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// Whether a hard disk may be asked for its temperature and SMART now. Every command to a disk resets its idle timer and wakes it from standby
/// (the reason smartctl has "-n standby"), so a disk asked every 5 s never spins down. A hard disk (one with a seek penalty) is therefore asked
/// only while Windows has it powered up (GetDevicePowerState), only when it read or wrote since it was last asked (DISK_PERFORMANCE – the
/// counters of the disk driver, no command to the disk) and at most every <see cref="Interval"/>. An idle disk spins down as Windows' power plan
/// says; its last values stay. SSDs and NVMe drives are asked as before. Used from one thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class HardDiskGuard
{
    /// <summary>The shortest time between two questions to one hard disk.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly Dictionary<int, Asked> _asked = [];

    /// <summary>Whether the hard disk <paramref name="number"/> may be asked now (opens it with access 0 – no command reaches the disk).</summary>
    public bool MayQuery(int number, long nowMilliseconds)
    {
        using var handle = PhysicalDrives.Open(number);
        return handle is not null && MayQuery(number, handle, nowMilliseconds);
    }

    /// <summary>Whether the hard disk behind <paramref name="handle"/> may be asked now; a yes counts as asked.</summary>
    public bool MayQuery(int number, SafeFileHandle handle, long nowMilliseconds)
    {
        var counters = PhysicalDrives.Performance(handle);
        var last = _asked.GetValueOrDefault(number);
        if (!ShouldQuery(WindowsNative.DevicePowerState(handle), last?.Counters, counters, last is null || nowMilliseconds - last.Time >= Interval.TotalMilliseconds))
        {
            return false;
        }

        _asked[number] = new Asked(nowMilliseconds, counters);
        return true;
    }

    /// <summary>
    /// The rule (pure): never before the interval passed, never while Windows has the disk powered down; the first time when it is up; later only
    /// when it read or wrote since it was last asked (unknown counters: asked, as before).
    /// </summary>
    public static bool ShouldQuery(bool? poweredUp, DiskPerformance? lastAsked, DiskPerformance? now, bool due)
    {
        if (!due || poweredUp == false)
        {
            return false;
        }

        if (lastAsked is not { } before || now is not { } current)
        {
            return true;
        }

        return current.BytesRead != before.BytesRead || current.BytesWritten != before.BytesWritten;
    }

    private sealed record Asked(long Time, DiskPerformance? Counters);
}
