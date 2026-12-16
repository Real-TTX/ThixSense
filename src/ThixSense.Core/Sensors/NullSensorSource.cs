using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors;

/// <summary>No sensors at all: a system without a source (yet), or the platform source could not start. The overview says so.</summary>
public sealed class NullSensorSource : ISensorSource
{
    public static string NoSourceMessage => T("Keine Sensorquelle", "No sensor source");

    public SourceStatus Status { get; } = new(T("Keine", "None"), SourceState.Unavailable, NoSourceMessage,
        T("Für dieses System gibt es noch keine Sensorquelle. Mit „--demo“ zeigt ThixSense einen Beispielrechner.",
            "There is no sensor source for this system yet. With “--demo” ThixSense shows a sample computer."));

    public SensorCatalog Discover() => SensorCatalog.Empty;

    public bool Poll(IDictionary<string, double> values) => true;

    public void Dispose()
    {
    }
}
