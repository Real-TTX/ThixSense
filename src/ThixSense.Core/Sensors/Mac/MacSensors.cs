using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The sensor source of macOS: AppleSMC, IOHID temperatures, IOReport power and clocks, Mach load and memory, network, disks, battery and GPU – no
/// rights needed (<see cref="MacSensorSource"/>). Keys: smc/&lt;KEY&gt;, hid/&lt;name&gt;, ioreport/…, mach/…, gpu/&lt;n&gt;/…, disk/&lt;bsd&gt;/…,
/// net/&lt;interface&gt;/…, battery/… (docs/API.md, macOS).
/// </summary>
[SupportedOSPlatform("macos")]
public static class MacSensors
{
    /// <summary>A new macOS source (cheap: it reads the machine at its first discovery, on the hub's thread).</summary>
    public static ISensorSource Create() => new MacSensorSource();
}
