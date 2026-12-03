using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The sensor source of macOS: AppleSMC, IOHID temperatures, IOReport power and clocks, Mach load and memory, network, disks, battery and GPU –
/// no rights needed. Placeholder until the macOS source is built.
/// </summary>
[SupportedOSPlatform("macos")]
public static class MacSensors
{
    public static ISensorSource Create() => new NullSensorSource();
}
