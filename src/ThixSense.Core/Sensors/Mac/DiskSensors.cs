using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// Every physical disk ("disk/disk0" …): read and write rate (B/s) and activity (% of the time busy), every tick from the IOBlockStorageDriver
/// counters over the real elapsed time. The first internal disk also carries the drive temperatures of the SMC and IOHID. A disk that comes or goes
/// makes the hub discover again.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class DiskSensors : IMacSensorGroup
{
    private readonly Dictionary<string, DiskCounters> _previous = new(StringComparer.Ordinal);
    private long _previousTimestamp;

    public string Area => "disk";

    public void Discover(MacCatalogBuilder catalog)
    {
        _previous.Clear();
        _previousTimestamp = Stopwatch.GetTimestamp();
        foreach (var disk in DiskCounterReader.ReadAll().OrderBy(disk => disk.BsdName, Comparer<string>.Create(MacCatalogBuilder.NaturalCompare)))
        {
            var key = $"disk/{disk.BsdName}";
            if (disk.IsInternal)
            {
                catalog.InternalDiskKey ??= key;
            }

            catalog.AddHardware(key, disk.Model.Length > 0 ? disk.Model : disk.BsdName, HardwareKind.Storage);
            catalog.AddSensor($"{key}/activity", key, "Aktivität", SensorKind.Load);
            catalog.AddSensor($"{key}/read", key, "Lesen", SensorKind.Throughput);
            catalog.AddSensor($"{key}/write", key, "Schreiben", SensorKind.Throughput);
            _previous[disk.BsdName] = disk;
        }
    }

    public void Poll(MacTick tick)
    {
        var current = DiskCounterReader.ReadAll();
        if (!_previous.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(current.Select(disk => disk.BsdName)))
        {
            tick.HardwareChanged = true;
        }

        var seconds = Stopwatch.GetElapsedTime(_previousTimestamp, tick.Timestamp).TotalSeconds;
        _previousTimestamp = tick.Timestamp;
        foreach (var disk in current)
        {
            if (!_previous.TryGetValue(disk.BsdName, out var before))
            {
                continue;
            }

            var key = $"disk/{disk.BsdName}";
            tick.Set($"{key}/read", MacSensorMath.Rate(before.BytesRead, disk.BytesRead, seconds));
            tick.Set($"{key}/write", MacSensorMath.Rate(before.BytesWritten, disk.BytesWritten, seconds));
            tick.Set($"{key}/activity", ActivityPercent(MacSensorMath.Rate(before.BusyNanoseconds, disk.BusyNanoseconds, seconds)));
            _previous[disk.BsdName] = disk;
        }
    }

    public void Dispose()
    {
    }

    /// <summary>Busy nanoseconds per second → % (overlapping requests can add up beyond the interval: at most 100).</summary>
    private static double? ActivityPercent(double? busyNanosecondsPerSecond) =>
        busyNanosecondsPerSecond is { } busy ? Math.Min(100, busy / 1e9 * 100) : null;
}
