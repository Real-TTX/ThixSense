using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The sensor source of Windows (DESIGN › Platform notes): LibreHardwareMonitor in this process for what needs no rights (loads, GPU, memory,
/// network, battery, controllers – plus ThixSense's own readers for CPU power and clocks and the drives) and, when it answers, the sensor service
/// for what needs rights (CPU temperatures, voltages, mainboard fans, SMART). Both under LHM's keys: the service's sensors replace those of the
/// same key, the rest is kept; only activity and rates of the drives stay this process's (measured every poll here). The service is looked for at
/// the first discovery and then every 30 s while it is missing, so installing it switches over without a restart (and
/// <see cref="WindowsSensors.CheckServiceSoon"/> right after an install). A service that breaks off is dropped at once: the next poll is in process.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsSensorSource : RawSensorSource
{
    public static readonly TimeSpan ServiceCheckInterval = TimeSpan.FromSeconds(30);

    private readonly Func<RawSensorSource> _createLocal;
    private readonly Func<ServiceConnection> _connectService;
    private readonly Func<long> _milliseconds;
    private readonly Func<RoleContext> _roleContext;
    private readonly Func<IReadOnlySet<string>> _localPreferredKeys;
    private RawSensorSource? _local;
    private ServiceSensorSource? _service;
    private ServiceAvailability _availability = ServiceAvailability.NotInstalled;
    private string? _serviceDetail;
    private long _nextServiceCheck;
    private (long Local, long Service, bool Connected) _parts = (-1, -1, false);
    private RawCatalog _merged = RawCatalog.Empty;
    private long _version;

    /// <param name="createLocal">LibreHardwareMonitor in this process (created at the first discovery).</param>
    /// <param name="connectService">Looks for the sensor service (<see cref="ServiceSensorSource.Connect"/>).</param>
    /// <param name="localPreferredKeys">The keys whose values of this process win over the service's (the drives' activity and rates).</param>
    /// <param name="roleContext">The system drive and the default route's adapter.</param>
    /// <param name="milliseconds">The clock of the 30 s checks (tests).</param>
    public WindowsSensorSource(Func<RawSensorSource> createLocal, Func<ServiceConnection> connectService, Func<IReadOnlySet<string>>? localPreferredKeys = null,
        Func<RoleContext>? roleContext = null, Func<long>? milliseconds = null)
    {
        _createLocal = createLocal;
        _connectService = connectService;
        _localPreferredKeys = localPreferredKeys ?? (() => new HashSet<string>());
        _roleContext = roleContext ?? (() => RoleContext.None);
        _milliseconds = milliseconds ?? (() => Environment.TickCount64);
    }

    /// <summary>How the service answered at the last look.</summary>
    public ServiceAvailability ServiceAvailability => _availability;

    public override SourceStatus Status
    {
        get
        {
            if (_service is { } service)
            {
                return service.Status;
            }

            var local = _local?.Status ?? new SourceStatus("LibreHardwareMonitor", SourceState.Limited, "Sensoren werden gesucht …");
            return _availability == ServiceAvailability.Outdated && local.State != SourceState.Unavailable
                ? local with
                {
                    State = SourceState.Limited,
                    Message = "Der Sensordienst ist veraltet und wird nicht genutzt – ohne ihn fehlen CPU-Temperaturen, Spannungen und Lüfter.",
                    Hint = "Sensordienst aktualisieren (Einstellungen › Sensoren).",
                }
                : local;
        }
    }

    public override RawCatalog DiscoverRaw()
    {
        _local ??= _createLocal();
        if (_service is null && _milliseconds() >= _nextServiceCheck)
        {
            LookForService();
        }

        var local = _local.DiscoverRaw();
        RawCatalog? service = null;
        if (_service is not null)
        {
            try
            {
                service = _service.DiscoverRaw();
            }
            catch (Exception exception) when (exception is IOException or SensorProtocolException or ObjectDisposedException)
            {
                DropService(exception.Message);
            }
        }

        var parts = (local.Version, service?.Version ?? -1, service is not null);
        if (parts != _parts)
        {
            _parts = parts;
            _merged = RawCatalog.Merge(local, service, ++_version);
        }

        return _merged;
    }

    public override bool PollRaw(IDictionary<string, double> values)
    {
        if (_local is null)
        {
            return false;
        }

        var unchanged = _local.PollRaw(values);
        if (_service is null)
        {
            var requested = WindowsSensors.TakeServiceCheckRequest();
            if (requested || _milliseconds() >= _nextServiceCheck)
            {
                LookForService();
                unchanged &= _service is null;
            }

            return unchanged;
        }

        var preferred = _localPreferredKeys();
        var serviceValues = new Dictionary<string, double>();
        try
        {
            unchanged &= _service.PollRaw(serviceValues);
        }
        catch (Exception exception) when (exception is IOException or SensorProtocolException or ObjectDisposedException)
        {
            DropService(exception.Message);
            return false;
        }

        foreach (var (key, value) in serviceValues)
        {
            if (!preferred.Contains(key) || !values.ContainsKey(key))
            {
                values[key] = value;
            }
        }

        return unchanged;
    }

    public override void Dispose()
    {
        _service?.Dispose();
        _service = null;
        _local?.Dispose();
        _local = null;
    }

    protected override RoleContext ReadRoleContext() => _roleContext();

    private void LookForService()
    {
        _nextServiceCheck = _milliseconds() + (long)ServiceCheckInterval.TotalMilliseconds;
        ServiceConnection connection;
        try
        {
            connection = _connectService();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            connection = new ServiceConnection(ServiceAvailability.NoAnswer, Detail: exception.Message);
        }

        if (connection.Availability != _availability || connection.Detail != _serviceDetail)
        {
            Log.Info($"Sensor service: {connection.Availability}{(connection.Detail is null ? "" : $" ({connection.Detail})")}");
        }

        _availability = connection.Availability;
        _serviceDetail = connection.Detail;
        _service = connection.Source;
    }

    private void DropService(string reason)
    {
        Log.Warning($"The sensor service broke off ({reason}): reading in this process");
        _service?.Dispose();
        _service = null;
        _availability = ServiceAvailability.NoAnswer;
        _serviceDetail = reason;
        // the service restarts itself after a failure: look again soon
        _nextServiceCheck = _milliseconds() + 5_000;
    }
}

/// <summary>The role context of this computer: the disk of %SystemDrive% and the adapter of the default route.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRoleContext
{
    public static RoleContext Read()
    {
        try
        {
            return new RoleContext(PhysicalDrives.SystemDiskNumber(), NetworkInterfaces.PrimaryAdapter(NetworkInterfaces.Read()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ExternalException)
        {
            Log.Warning($"The system drive and the network route could not be read: {exception.Message}");
            return RoleContext.None;
        }
    }
}
