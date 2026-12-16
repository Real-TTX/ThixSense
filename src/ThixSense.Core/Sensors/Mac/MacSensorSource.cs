using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The sensor source of macOS: Mach (load, memory), SMC (temperatures, fans, power, voltages, currents), IOHID (Apple Silicon temperatures), IOReport
/// (Apple Silicon power and clocks), IOAccelerator (GPU), IOBlockStorageDriver (disks), IFMIB (network) and AppleSmartBattery – no root, no
/// entitlement. Every area is optional and guarded: a missing service (VM, Intel, Rosetta, a future macOS) yields fewer sensors, an exception turns
/// only its area off (after 3 in a row; a new discovery tries again) and never leaves Poll. Native code that crashes cannot be caught in .NET:
/// that is why the readers check every pointer, type and format before they use it. Called only from the hub's polling thread.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacSensorSource : ISensorSource
{
    private const int MaximumFailures = 3;

    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);
    private MacPlatform? _platform;
    private SmcSensors? _smc;
    private HidSensors? _hid;
    private IOReportSensors? _ioReport;
    private IMacSensorGroup[] _discoveryOrder = [];
    private IMacSensorGroup[] _pollOrder = [];
    private HashSet<string> _keys = new(StringComparer.Ordinal);
    private long _version;
    private ulong _lastTickNanoseconds;
    private bool _wasFrozen;

    public SourceStatus Status { get; private set; } = new(MacSourceStatus.SourceName, SourceState.Unavailable, T("Wird gestartet …", "Starting …"));

    public SensorCatalog Discover()
    {
        var platform = EnsureGroups();
        var catalog = new MacCatalogBuilder(platform.ChipName, platform.IsAppleSilicon);
        _failures.Clear();
        foreach (var group in _discoveryOrder)
        {
            Guard(group, () => group.Discover(catalog));
        }

        var built = catalog.Build(++_version);
        _keys = built.Sensors.Select(sensor => sensor.Key).ToHashSet(StringComparer.Ordinal);
        _wasFrozen = false;
        Status = BuildStatus();
        Log.Info($"macOS sensors: {Describe(platform)} – {_keys.Count} sensors ({CountByArea(built)}), status {Status.State}");
        return built;
    }

    public bool Poll(IDictionary<string, double> values)
    {
        if (_platform is null)
        {
            return false; // not discovered yet
        }

        // Stopwatch is CLOCK_UPTIME_RAW on macOS and stops while the Mac sleeps: the sleep shows only on a clock that keeps counting.
        var nanoseconds = ContinuousNanoseconds();
        var afterSleep = MacSensorMath.IsAfterSleep(_lastTickNanoseconds, nanoseconds);
        _lastTickNanoseconds = nanoseconds;
        var tick = new MacTick(new Dictionary<string, double>(StringComparer.Ordinal), Stopwatch.GetTimestamp(), afterSleep);
        foreach (var group in _pollOrder)
        {
            Guard(group, () => group.Poll(tick));
        }

        foreach (var (key, value) in tick.Values)
        {
            if (_keys.Contains(key) && double.IsFinite(value))
            {
                values[key] = value;
            }
        }

        var frozen = _ioReport?.IsCpuPowerFrozen == true;
        if (frozen != _wasFrozen)
        {
            _wasFrozen = frozen;
            Status = BuildStatus();
        }

        return !tick.HardwareChanged;
    }

    public void Dispose()
    {
        foreach (var group in _discoveryOrder)
        {
            try
            {
                group.Dispose();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Warning($"macOS sensors: closing {group.Area} failed: {exception.Message}");
            }
        }

        _discoveryOrder = [];
        _pollOrder = [];
        _keys.Clear();
    }

    /// <summary>
    /// The platform and the areas, made at the first discovery (on the polling thread: under Rosetta the chip name needs a program). Discovery
    /// order: what others refer to first (clusters, the first GPU, the internal disk, the primary interface, the battery, the system power);
    /// poll order: what the IOReport guards need (system power, CPU load) first.
    /// </summary>
    private MacPlatform EnsureGroups()
    {
        if (_platform is { } known)
        {
            return known;
        }

        var platform = ReadPlatform();
        _platform = platform;
        var mach = new MachSensors();
        var gpu = new GpuSensors(platform);
        var disks = new DiskSensors();
        var network = new NetworkSensors();
        var battery = new BatterySensors();
        _smc = new SmcSensors(platform);
        _hid = new HidSensors();
        _ioReport = new IOReportSensors(platform);
        _discoveryOrder = [mach, gpu, disks, network, battery, _smc, _hid, _ioReport];
        _pollOrder = [mach, _smc, _hid, _ioReport, gpu, disks, network, battery];
        return platform;
    }

    private static MacPlatform ReadPlatform()
    {
        try
        {
            return MacPlatform.Read();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"macOS sensors: the platform could not be read ({exception.GetType().Name}: {exception.Message})");
            return MacPlatform.Unknown;
        }
    }

    private SourceStatus BuildStatus()
    {
        var platform = _platform ?? MacPlatform.Unknown;
        var hasTemperatures = _hid?.HasSensors == true || _keys.Any(key => key.StartsWith("smc/T", StringComparison.Ordinal));
        return MacSourceStatus.Build(_keys.Count, platform.IsVirtualMachine, platform.IsTranslated, _smc?.IsOpen == true, hasTemperatures,
            _ioReport?.IsCpuPowerFrozen == true);
    }

    /// <summary>Runs one area; an exception is logged and counted, after 3 in a row the area stays off until the next discovery.</summary>
    private void Guard(IMacSensorGroup group, Action action)
    {
        var failures = _failures.GetValueOrDefault(group.Area);
        if (failures >= MaximumFailures)
        {
            return;
        }

        try
        {
            action();
            _failures[group.Area] = 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failures[group.Area] = failures + 1;
            var off = failures + 1 >= MaximumFailures ? ", turned off until the next discovery" : "";
            Log.Warning($"macOS sensors: {group.Area} failed ({failures + 1}×{off}): {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>CLOCK_MONOTONIC_RAW in nanoseconds (counts the sleep); the wall clock should libSystem ever refuse it.</summary>
    private static ulong ContinuousNanoseconds()
    {
        try
        {
            var nanoseconds = MacNative.clock_gettime_nsec_np(MacNative.ClockMonotonicRaw);
            if (nanoseconds != 0)
            {
                return nanoseconds;
            }
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            // falls through to the wall clock
        }

        return (ulong)DateTime.UtcNow.Ticks * 100;
    }

    private static string Describe(MacPlatform platform) =>
        $"{(platform.ChipName.Length > 0 ? platform.ChipName : "unknown chip")} ({platform.Family} {platform.Tier}), {platform.Model}, macOS {platform.OsVersion}"
        + (platform.IsVirtualMachine ? ", virtual machine" : "") + (platform.IsTranslated ? ", Rosetta" : "");

    private static string CountByArea(SensorCatalog catalog) =>
        string.Join(", ", catalog.Sensors.GroupBy(sensor => sensor.Key.Split('/')[0]).Select(group => $"{group.Key} {group.Count()}"));
}
