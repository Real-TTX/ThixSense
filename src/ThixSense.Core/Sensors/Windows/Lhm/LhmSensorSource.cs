using System.Runtime.Versioning;
using LibreHardwareMonitor.Hardware;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows.Lhm;

/// <summary>
/// LibreHardwareMonitor in the app's process (research §1.4): loads, GPU (NVAPI/ADL/D3DKMT), memory, network, battery and USB controllers work
/// without rights. What LHM cannot read then is filled from Windows' own interfaces under LHM's keys: CPU power and clocks
/// (<see cref="CpuCounterReader"/>) and the drives (<see cref="DriveSensorReader"/>). Network: only real adapters (GetIfTable2), named by their
/// description. Opened at the first discovery on the hub's thread (0.6–1.5 s); everything runs on that thread. When LHM does not open it is
/// tried again after 1, 2, 4 … at most 15 minutes (LHM cannot close what a failed open left behind, so not every minute); everything the failed
/// attempt made is released.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class LhmSensorSource : RawSensorSource
{
    public static string Hint => T("Für CPU-Temperaturen, Spannungen und Lüfter den Sensordienst einrichten (Einstellungen › Sensoren).",
        "Set up the sensor service for CPU temperatures, voltages and fans (Settings › Sensors).");


    private readonly bool _elevated = ElevationService.IsElevated;
    private readonly bool _pawnIo = LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled;
    private LhmReader? _reader;
    private CpuCounterReader? _cpuCounters;
    private DriveSensorReader? _drives;
    private RawCatalog _catalog = RawCatalog.Empty;
    private long _version;
    private long _nextRetry;
    private int _failedAttempts;
    private SourceStatus _status = new("LibreHardwareMonitor", SourceState.Limited, T("Sensoren werden gesucht …", "Looking for sensors …"));

    /// <summary>The keys whose values this process measures more often than the service (the drives' activity and rates).</summary>
    public IReadOnlySet<string> FrequentKeys => _drives?.FrequentKeys ?? new HashSet<string>();

    public override SourceStatus Status => _status;

    /// <summary>Without administrator rights and PawnIO: CPU temperatures, voltages and the mainboard stay closed.</summary>
    private bool IsLimited => !(_elevated && _pawnIo);

    public override RawCatalog DiscoverRaw()
    {
        try
        {
            if (_reader is null)
            {
                var groups = LhmGroups.InProcess(_elevated, _pawnIo);
                _cpuCounters = IsLimited ? new CpuCounterReader() : null;
                _drives = groups.Storage ? null : new DriveSensorReader();
                _reader = new LhmReader(groups);
                _reader.Open();
            }

            _reader.Refresh();
            _cpuCounters?.Map(_reader.SensorsOf("Cpu"));
            var filled = _cpuCounters?.FilledKeys ?? new HashSet<string>();
            var adapters = NetworkInterfaces.Read();
            var hardwareAdapters = adapters.Where(row => row.IsHardware).ToDictionary(row => row.Id);
            var lhm = _reader.Catalog(IsLimited, filled,
                include: hardware => hardware.HardwareType != HardwareType.Network || adapters.Count == 0
                                     || (SensorMapping.NetworkAdapterOf(hardware.Identifier.ToString()) is { } id && hardwareAdapters.ContainsKey(id)),
                nameOf: hardware => SensorMapping.NetworkAdapterOf(hardware.Identifier.ToString()) is { } id && hardwareAdapters.TryGetValue(id, out var row)
                                    && row.Description.Length > 0
                    ? row.Description
                    : null);
            var (driveHardware, driveSensors) = _drives?.Discover() ?? ([], []);
            _catalog = new RawCatalog([.. lhm.Hardware, .. driveHardware], [.. lhm.Sensors, .. driveSensors], ++_version);
            _failedAttempts = 0;
            _status = IsLimited
                ? new SourceStatus("LibreHardwareMonitor", SourceState.Limited,
                    T("Ohne Sensordienst: Auslastung, Takt, Leistung, Grafik, Speicher, Netzwerk und Laufwerke – CPU-Temperaturen, Spannungen und Lüfter fehlen.",
                        "Without the sensor service: load, clock, power, graphics, memory, network and drives – CPU temperatures, voltages and fans are missing."),
                    Hint)
                : new SourceStatus("LibreHardwareMonitor", SourceState.Full, T("Alle Sensoren (ThixSense läuft mit Administratorrechten und PawnIO).",
                    "All sensors (ThixSense runs with administrator rights and PawnIO)."));
            return _catalog;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // LHM did not open: no sensors for now, tried again later (never every tick – opening costs a second); what the attempt made is released
            _failedAttempts++;
            var delay = RetrySchedule.DelayAfter(_failedAttempts);
            Log.Error($"LibreHardwareMonitor could not start (attempt {_failedAttempts}, again in {delay.TotalMinutes:0} min)", exception);
            ReleaseReaders();
            _nextRetry = Environment.TickCount64 + (long)delay.TotalMilliseconds;
            _status = new SourceStatus("LibreHardwareMonitor", SourceState.Unavailable, F("LibreHardwareMonitor konnte nicht starten: {0}", "LibreHardwareMonitor could not start: {0}", exception.Message),
                delay.TotalMinutes >= 2
                    ? F("ThixSense versucht es in {0:0} Minuten erneut.", "ThixSense will try again in {0:0} minutes.", delay.TotalMinutes)
                    : F("ThixSense versucht es in {0:0} Minute erneut.", "ThixSense will try again in {0:0} minute.", delay.TotalMinutes));
            _catalog = new RawCatalog([], [], ++_version);
            return _catalog;
        }
    }

    public override bool PollRaw(IDictionary<string, double> values)
    {
        if (_reader is null)
        {
            return Environment.TickCount64 < _nextRetry;
        }

        var unchanged = _reader.Update(values);
        _cpuCounters?.Fill(values);
        // a drive that came, went or is another one now: discover again
        unchanged &= _drives?.Poll(values) ?? true;
        return unchanged;
    }

    public override void Dispose() => ReleaseReaders();

    private void ReleaseReaders()
    {
        _cpuCounters?.Dispose();
        _cpuCounters = null;
        _drives = null;
        _reader?.Dispose();
        _reader = null;
    }

    protected override RoleContext ReadRoleContext() => WindowsRoleContext.Read();
}
