using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors;

/// <summary>
/// Where the values come from: the platform source of this computer (Windows: LibreHardwareMonitor in process and the sensor service; macOS:
/// IOKit, IOReport, Mach …), the demo source (snapshots, tests, "--demo") or none. Only <see cref="Business.SensorHub"/> calls a source, always
/// from its own polling thread (never two calls at once). A source never throws for a missing sensor: it yields fewer sensors.
/// </summary>
public interface ISensorSource : IDisposable
{
    /// <summary>How much the source can read on this computer (Full, Limited, Unavailable) in words.</summary>
    SourceStatus Status { get; }

    /// <summary>The hardware and its sensors. Called at the start and whenever <see cref="Poll"/> says the catalog changed.</summary>
    SensorCatalog Discover();

    /// <summary>
    /// Fills the current values (sensor key → value in the base unit of its kind; a sensor without a value now is left out). Returns false when the
    /// hardware changed (a drive plugged in, a GPU woke up): the hub discovers again and polls once more.
    /// </summary>
    bool Poll(IDictionary<string, double> values);
}
