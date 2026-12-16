using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// Every physical disk ("disk/disk0" …): read and write rate (B/s) and activity (% of the time busy), every tick from the IOBlockStorageDriver
/// counters over the real elapsed time (at least 100 ms: <see cref="CounterWindow{T}"/>; the baseline stays over a new discovery). The first
/// internal disk also carries the drive temperatures of the SMC and IOHID. A disk that comes or goes makes the hub discover again; a new disk has
/// rates from its second poll on.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class DiskSensors : IMacSensorGroup
{
    private readonly CounterWindow<Dictionary<string, DiskCounters>> _window = new();
    private HashSet<string> _discovered = new(StringComparer.Ordinal);

    public string Area => "disk";

    public void Discover(MacCatalogBuilder catalog)
    {
        _discovered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var disk in DiskCounterReader.ReadAll().OrderBy(disk => disk.BsdName, Comparer<string>.Create(MacCatalogBuilder.NaturalCompare)))
        {
            var key = $"disk/{disk.BsdName}";
            if (disk.IsInternal)
            {
                catalog.InternalDiskKey ??= key;
            }

            catalog.AddHardware(key, disk.Model.Length > 0 ? disk.Model : disk.BsdName, HardwareKind.Storage);
            catalog.AddSensor($"{key}/activity", key, T("Aktivität", "Activity"), SensorKind.Load);
            catalog.AddSensor($"{key}/read", key, T("Lesen", "Read"), SensorKind.Throughput);
            catalog.AddSensor($"{key}/write", key, T("Schreiben", "Write"), SensorKind.Throughput);
            _discovered.Add(disk.BsdName);
        }
    }

    public void Poll(MacTick tick)
    {
        var disks = DiskCounterReader.ReadAll();
        var timestamp = Stopwatch.GetTimestamp();
        var current = new Dictionary<string, DiskCounters>(StringComparer.Ordinal);
        foreach (var disk in disks)
        {
            current[disk.BsdName] = disk;
        }

        if (!_discovered.SetEquals(current.Keys))
        {
            tick.HardwareChanged = true;
        }

        if (_window.Advance(current, timestamp, tick.AfterSleep) is not { } window)
        {
            _window.RepeatLast(tick); // too soon after the last poll (a new discovery in this tick): the rates of the last full window
            return;
        }

        foreach (var (name, disk) in current)
        {
            if (!window.Previous.TryGetValue(name, out var before))
            {
                continue; // a new disk: rates from the next poll on
            }

            var key = $"disk/{name}";
            _window.Set(tick, $"{key}/read", MacSensorMath.Rate(before.BytesRead, disk.BytesRead, window.Seconds));
            _window.Set(tick, $"{key}/write", MacSensorMath.Rate(before.BytesWritten, disk.BytesWritten, window.Seconds));
            _window.Set(tick, $"{key}/activity", ActivityPercent(MacSensorMath.Rate(before.BusyNanoseconds, disk.BusyNanoseconds, window.Seconds)));
        }
    }

    public void Dispose()
    {
    }

    /// <summary>Busy nanoseconds per second → % (overlapping requests can add up beyond the interval: at most 100).</summary>
    private static double? ActivityPercent(double? busyNanosecondsPerSecond) =>
        busyNanosecondsPerSecond is { } busy ? Math.Min(100, busy / 1e9 * 100) : null;
}
