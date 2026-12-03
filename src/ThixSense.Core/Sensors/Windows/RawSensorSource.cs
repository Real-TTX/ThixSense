using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// A Windows source that reads in LibreHardwareMonitor's words (<see cref="RawCatalog"/>) – LHM in this process, the sensor service, or both
/// together – and hands the hub ThixSense's catalog: <see cref="SensorMapping.Build"/> (kinds, German names, order, roles, derived sensors) once
/// per raw version, so the hub gets the same catalog reference as long as nothing changed. After every poll the values are scaled into their base
/// unit where LHM's differs (power-on hours → seconds) and the derived sensors get their values.
/// </summary>
internal abstract class RawSensorSource : ISensorSource
{
    private MappedCatalog? _mapped;
    private long _mappedRawVersion = -1;
    private long _version;

    public abstract SourceStatus Status { get; }

    /// <summary>The hardware and sensors in LHM's words; <see cref="RawCatalog.Version"/> grows when something changed.</summary>
    public abstract RawCatalog DiscoverRaw();

    /// <summary>The values in LHM's keys (base units); false: the hardware changed.</summary>
    public abstract bool PollRaw(IDictionary<string, double> values);

    public SensorCatalog Discover()
    {
        var raw = DiscoverRaw();
        if (_mapped is not null && raw.Version == _mappedRawVersion)
        {
            return _mapped.Catalog;
        }

        _mapped = SensorMapping.Build(raw, ReadRoleContext(), ++_version);
        _mappedRawVersion = raw.Version;
        return _mapped.Catalog;
    }

    public bool Poll(IDictionary<string, double> values)
    {
        var unchanged = PollRaw(values);
        if (_mapped is { } mapped)
        {
            SensorMapping.ApplyScales(mapped.Scales, values);
            SensorMapping.ApplyDerived(mapped.Derived, values);
        }

        return unchanged;
    }

    public abstract void Dispose();

    /// <summary>The system drive and the default route's adapter (for the roles); tests and the service need none.</summary>
    protected virtual RoleContext ReadRoleContext() => RoleContext.None;
}
