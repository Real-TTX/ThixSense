using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The sensor source of Windows: the sensor service (LocalSystem, PawnIO) when it runs, else LibreHardwareMonitor in this process plus what
/// Windows gives without rights. Placeholder until the Windows source is built.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsSensors
{
    public static ISensorSource Create() => new NullSensorSource();
}
