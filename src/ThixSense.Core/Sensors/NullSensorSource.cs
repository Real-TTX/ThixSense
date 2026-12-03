using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors;

/// <summary>No sensors at all: a system without a source (yet), or the platform source could not start. The overview says so.</summary>
public sealed class NullSensorSource : ISensorSource
{
    public const string NoSourceMessage = "Keine Sensorquelle";

    public SourceStatus Status { get; } = new("Keine", SourceState.Unavailable, NoSourceMessage,
        "Für dieses System gibt es noch keine Sensorquelle. Mit „--demo“ zeigt ThixSense einen Beispielrechner.");

    public SensorCatalog Discover() => SensorCatalog.Empty;

    public bool Poll(IDictionary<string, double> values) => true;

    public void Dispose()
    {
    }
}
