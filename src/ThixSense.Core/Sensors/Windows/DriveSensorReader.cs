using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The drives without rights (LibreHardwareMonitor finds none then): what Windows answers on a handle opened with access 0 – temperature, the
/// NVMe health log (life, data read and written, power cycles and hours), activity and rates, space. Under LibreHardwareMonitor's OWN keys,
/// names and indices (StorageDevice 0.9.6: "/nvme/0", temperature/0 "Composite Temperature", level/20 "Life" …), so the sensor service's SMART
/// readings later replace them under the same keys. Temperatures, health and space every 5 s – a hard disk only when
/// <see cref="HardDiskGuard"/> allows it, so it can spin down –; activity and rates every poll. Every 5 s it also checks that the same drives are
/// there under the same numbers (a USB drive plugged in or out, another drive under a number): then <see cref="Poll"/> says "changed".
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DriveSensorReader
{
    private static readonly TimeSpan SlowInterval = TimeSpan.FromSeconds(5);

    private readonly List<DriveState> _drives = [];
    private readonly RepeatedFailures _failures = new();
    private readonly HardDiskGuard _hardDisks = new();
    private IReadOnlyList<int> _numbers = [];
    private long _nextCheck;

    /// <summary>The keys of the activity and rates: measured here every poll, so they win over the service's (which reads SMART every 5 s).</summary>
    public IReadOnlySet<string> FrequentKeys { get; private set; } = new HashSet<string>();

    /// <summary>The drives as hardware with their sensors (each drive probed once; a failing drive is left out).</summary>
    public (IReadOnlyList<RawHardware> Hardware, IReadOnlyList<RawSensor> Sensors) Discover()
    {
        _drives.Clear();
        var volumes = VolumesByDisk();
        var hardware = new List<RawHardware>();
        var sensors = new List<RawSensor>();
        _numbers = PhysicalDrives.Numbers();
        _nextCheck = Stopwatch.GetTimestamp() + (long)(SlowInterval.TotalSeconds * Stopwatch.Frequency);
        foreach (var number in _numbers)
        {
            try
            {
                if (Probe(number, volumes.GetValueOrDefault(number) ?? []) is not { } drive)
                {
                    continue;
                }

                _drives.Add(drive);
                hardware.Add(new RawHardware(drive.Identity.Key, drive.Identity.Model, "Storage"));
                sensors.AddRange(drive.Sensors);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Log.Warning($"Drive {number} could not be read: {exception.Message}");
            }
        }

        FrequentKeys = _drives.SelectMany(drive => drive.Sensors.Where(sensor => sensor.Index is >= 51 and <= 55)).Select(sensor => sensor.Key).ToHashSet();
        return (hardware, sensors);
    }

    /// <summary>
    /// Writes the values of the drives; false when the drives changed (one came or went, or another drive has a number now – its values must never
    /// show under the old drive's key): discover again.
    /// </summary>
    public bool Poll(IDictionary<string, double> values)
    {
        var now = Stopwatch.GetTimestamp();
        var check = now >= _nextCheck;
        if (check)
        {
            _nextCheck = now + (long)(SlowInterval.TotalSeconds * Stopwatch.Frequency);
            if (!PhysicalDrives.Numbers().SequenceEqual(_numbers))
            {
                return false;
            }
        }

        foreach (var drive in _drives)
        {
            try
            {
                using var handle = PhysicalDrives.Open(drive.Identity.Number);
                if (handle is null || (check && !IsSameDrive(drive.Identity, PhysicalDrives.Descriptor(handle))))
                {
                    return false;
                }

                if (drive.NextSlowRead <= now)
                {
                    drive.NextSlowRead = now + (long)(SlowInterval.TotalSeconds * Stopwatch.Frequency);
                    if (!IsHardDisk(drive.Identity) || _hardDisks.MayQuery(drive.Identity.Number, handle, Environment.TickCount64))
                    {
                        drive.SlowValues = ReadSlow(drive, handle);
                    }
                }

                foreach (var (key, value) in drive.SlowValues)
                {
                    values[key] = value;
                }

                ReadPerformance(drive, handle, now, values);
                _failures.Succeeded(drive.Identity.Key);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _failures.Failed(drive.Identity.Key, exception.Message);
            }
        }

        return true;
    }

    /// <summary>Whether the drive under a number is still the one found at the discovery (model and bus; null: it does not answer).</summary>
    public static bool IsSameDrive(DriveIdentity known, (string Model, int BusType)? now) =>
        now is { } current && current.Model == known.Model && current.BusType == known.BusType;

    /// <summary>A disk that spins (a seek penalty, not NVMe): asked only when <see cref="HardDiskGuard"/> allows it.</summary>
    private static bool IsHardDisk(DriveIdentity identity) => identity.IncursSeekPenalty == true && !identity.IsNvme;

    private static DriveState? Probe(int number, IReadOnlyList<string> volumes)
    {
        using var handle = PhysicalDrives.Open(number);
        if (handle is null || PhysicalDrives.Identify(handle, number) is not { } identity)
        {
            return null;
        }

        var key = identity.Key;
        var sensors = new List<RawSensor>();
        void Add(string type, int index, string name) => sensors.Add(new RawSensor($"{key}/{type.ToLowerInvariant()}/{index}", key, name, type, index));

        // a hard disk Windows has spun down is not woken for its temperature (it is found at a later discovery)
        var asleep = IsHardDisk(identity) && WindowsNative.DevicePowerState(handle) == false;
        var temperatures = asleep ? null : PhysicalDrives.Temperatures(handle);
        var health = identity.IsNvme ? PhysicalDrives.Health(handle) : null;
        if (identity.IsNvme)
        {
            if ((health is not null && double.IsFinite(health.CompositeCelsius)) || temperatures is { Current.Count: > 0 })
            {
                Add("Temperature", 0, "Composite Temperature");
            }

            for (var index = 0; health is not null && index < health.SensorCelsius.Count; index++)
            {
                if (health.SensorCelsius[index] is not null)
                {
                    Add("Temperature", index + 1, $"Temperature #{index + 1}");
                }
            }

            if (temperatures?.Warning is not null)
            {
                Add("Temperature", 10, "Warning Temperature");
            }

            if (temperatures?.Critical is not null)
            {
                Add("Temperature", 11, "Critical Temperature");
            }
        }
        else if (temperatures is { Current.Count: > 0 })
        {
            Add("Temperature", 0, "Temperature");
        }

        if (health is not null)
        {
            Add("Level", 20, "Life");
            Add("Data", 21, "Data Read");
            Add("Data", 22, "Data Written");
            Add("Factor", 23, "Power On Count");
            Add("Factor", 24, "Power On Hours");
        }

        if (volumes.Count > 0 && identity.SizeBytes > 0)
        {
            Add("Load", 30, "Used Space");
            Add("Data", 31, "Free Space");
        }

        if (identity.SizeBytes > 0)
        {
            Add("Data", 32, "Total Space");
        }

        if (PhysicalDrives.Performance(handle) is not null)
        {
            Add("Load", 51, "Read Activity");
            Add("Load", 52, "Write Activity");
            Add("Load", 53, "Total Activity");
            Add("Throughput", 54, "Read Rate");
            Add("Throughput", 55, "Write Rate");
        }

        return new DriveState(identity, volumes, sensors);
    }

    private static Dictionary<string, double> ReadSlow(DriveState drive, Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        const double bytesPerGb = 1024d * 1024 * 1024;
        var key = drive.Identity.Key;
        var values = new Dictionary<string, double>();
        var temperatures = PhysicalDrives.Temperatures(handle);
        var health = drive.Identity.IsNvme ? PhysicalDrives.Health(handle) : null;
        var current = health is not null && double.IsFinite(health.CompositeCelsius) ? health.CompositeCelsius
            : temperatures is { Current.Count: > 0 } ? temperatures.Current[0] : double.NaN;
        if (double.IsFinite(current))
        {
            values[$"{key}/temperature/0"] = current;
        }

        if (temperatures?.Warning is { } warning)
        {
            values[$"{key}/temperature/10"] = warning;
        }

        if (temperatures?.Critical is { } critical)
        {
            values[$"{key}/temperature/11"] = critical;
        }

        if (health is not null)
        {
            for (var index = 0; index < health.SensorCelsius.Count; index++)
            {
                if (health.SensorCelsius[index] is { } celsius)
                {
                    values[$"{key}/temperature/{index + 1}"] = celsius;
                }
            }

            values[$"{key}/level/20"] = Math.Max(0, 100 - health.PercentageUsed);
            values[$"{key}/data/21"] = health.DataReadGb;
            values[$"{key}/data/22"] = health.DataWrittenGb;
            values[$"{key}/factor/23"] = health.PowerCycles;
            values[$"{key}/factor/24"] = health.PowerOnHours;
        }

        if (drive.Identity.SizeBytes > 0)
        {
            values[$"{key}/data/32"] = drive.Identity.SizeBytes / bytesPerGb;
            if (drive.Volumes.Count > 0)
            {
                var free = FreeBytes(drive.Volumes);
                values[$"{key}/data/31"] = free / bytesPerGb;
                values[$"{key}/load/30"] = Math.Clamp(100 - 100d * free / drive.Identity.SizeBytes, 0, 100);
            }
        }

        return values;
    }

    /// <summary>Activity (LHM's math: time not idle of the time since the last query) and rates (bytes since the last poll per second).</summary>
    private static void ReadPerformance(DriveState drive, Microsoft.Win32.SafeHandles.SafeFileHandle handle, long now, IDictionary<string, double> values)
    {
        if (PhysicalDrives.Performance(handle) is not { } current)
        {
            return;
        }

        var key = drive.Identity.Key;
        if (drive.LastPerformance is { } last && current.QueryTime > last.QueryTime)
        {
            double queryTicks = current.QueryTime - last.QueryTime;
            values[$"{key}/load/51"] = Percent((current.ReadTime - last.ReadTime) / queryTicks);
            values[$"{key}/load/52"] = Percent((current.WriteTime - last.WriteTime) / queryTicks);
            values[$"{key}/load/53"] = 100 - Percent((current.IdleTime - last.IdleTime) / queryTicks);
            var seconds = (now - drive.LastPerformanceTime) / (double)Stopwatch.Frequency;
            if (seconds > 0)
            {
                values[$"{key}/throughput/54"] = Math.Max(0, (current.BytesRead - last.BytesRead) / seconds);
                values[$"{key}/throughput/55"] = Math.Max(0, (current.BytesWritten - last.BytesWritten) / seconds);
            }
        }

        drive.LastPerformance = current;
        drive.LastPerformanceTime = now;
    }

    private static double Percent(double fraction) => Math.Clamp(fraction * 100, 0, 100);

    /// <summary>The fixed volumes ("C:\") of each disk number.</summary>
    private static Dictionary<int, List<string>> VolumesByDisk()
    {
        var volumes = new Dictionary<int, List<string>>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || PhysicalDrives.DiskNumberOf(drive.Name[..2]) is not { } number)
                {
                    continue;
                }

                if (!volumes.TryGetValue(number, out var list))
                {
                    volumes[number] = list = [];
                }

                list.Add(drive.Name);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // a volume that does not answer has no space to show
            }
        }

        return volumes;
    }

    private static long FreeBytes(IReadOnlyList<string> volumes)
    {
        long free = 0;
        foreach (var volume in volumes)
        {
            try
            {
                free += new DriveInfo(volume).TotalFreeSpace;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the volume went away
            }
        }

        return free;
    }

    private sealed class DriveState(DriveIdentity identity, IReadOnlyList<string> volumes, IReadOnlyList<RawSensor> sensors)
    {
        public DriveIdentity Identity { get; } = identity;

        public IReadOnlyList<string> Volumes { get; } = volumes;

        public IReadOnlyList<RawSensor> Sensors { get; } = sensors;

        public long NextSlowRead { get; set; }

        public Dictionary<string, double> SlowValues { get; set; } = [];

        public DiskPerformance? LastPerformance { get; set; }

        public long LastPerformanceTime { get; set; }
    }
}
