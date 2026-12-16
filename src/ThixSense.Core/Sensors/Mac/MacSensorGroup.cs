using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// One area of the macOS source (Mach, SMC, IOHID, IOReport, GPU, disks, network, battery): it adds its hardware and sensors to the catalog and
/// fills their values on every tick. The source runs each area guarded: an exception turns only that area off, never the source.
/// </summary>
internal interface IMacSensorGroup : IDisposable
{
    /// <summary>"mach", "smc", "hid", "ioreport", "gpu", "disk", "network", "battery" (for the log).</summary>
    string Area { get; }

    /// <summary>
    /// Finds the hardware and sensors (again: what a former discovery found is dropped, but the counter baselines stay – rates are never
    /// computed over the few milliseconds between a discovery and the next poll).
    /// </summary>
    void Discover(MacCatalogBuilder catalog);

    /// <summary>Puts the values of this tick into <see cref="MacTick.Values"/> (base units); a sensor without a value now is left out.</summary>
    void Poll(MacTick tick);
}

/// <summary>One tick of the macOS source: the values so far (the areas poll in a fixed order), the time and what the areas noticed.</summary>
internal sealed class MacTick(IDictionary<string, double> values, long timestamp, bool afterSleep)
{
    public IDictionary<string, double> Values { get; } = values;

    /// <summary>Stopwatch.GetTimestamp() at the start of this tick (awake time; the counter areas take their own right after reading).</summary>
    public long Timestamp { get; } = timestamp;

    /// <summary>
    /// The tick before was more than 30 s ago on the clock that counts the sleep (<see cref="MacSensorMath.IsAfterSleep"/>): the Mac slept. The
    /// IOHID client is renewed, the battery read at once, the counter areas and IOReport start new baselines.
    /// </summary>
    public bool AfterSleep { get; } = afterSleep;

    /// <summary>Set by an area when a disk, an interface or a sensor came or went: the hub discovers again.</summary>
    public bool HardwareChanged { get; set; }

    /// <summary>Sets a value when there is a finite one.</summary>
    public void Set(string key, double? value)
    {
        if (value is { } number && double.IsFinite(number))
        {
            Values[key] = number;
        }
    }

    /// <summary>The value of this tick so far, or null.</summary>
    public double? ValueOf(string? key) => key is not null && Values.TryGetValue(key, out var value) ? value : null;
}

/// <summary>The state of the macOS source in words (pure).</summary>
internal static class MacSourceStatus
{
    public const string SourceName = "macOS";

    /// <summary>
    /// Unavailable without sensors; Limited in a VM, under Rosetta (with the hint to install the Apple Silicon version) or without the SMC; else
    /// Full. A hint when macOS 27 keeps the CPU power back.
    /// </summary>
    public static SourceStatus Build(int sensorCount, bool isVirtualMachine, bool isTranslated, bool hasSmc, bool hasTemperatures, bool cpuPowerFrozen)
    {
        if (sensorCount == 0)
        {
            return new SourceStatus(SourceName, SourceState.Unavailable, T("Keine Sensoren gefunden", "No sensors found"),
                T("macOS gibt diesem Mac keine Sensorwerte heraus. ThixSense versucht es beim nächsten Start erneut.",
                    "macOS doesn’t give out sensor values on this Mac. ThixSense will try again at the next start."));
        }

        if (isVirtualMachine)
        {
            return new SourceStatus(SourceName, SourceState.Limited, T("Virtuelle Maschine: keine Temperaturen, Lüfter und Leistungswerte",
                "Virtual machine: no temperatures, fans or power values"));
        }

        if (isTranslated)
        {
            return new SourceStatus(SourceName, SourceState.Limited, T("ThixSense läuft unter Rosetta: manche Sensoren fehlen", "ThixSense is running under Rosetta: some sensors are missing"),
                T("Die Apple-Silicon-Version installieren", "Install the Apple silicon version"));
        }

        if (!hasSmc)
        {
            var message = hasTemperatures
                ? T("Kein Zugriff auf den SMC: keine Lüfter und Leistungswerte", "No access to the SMC: no fans or power values")
                : T("Kein Zugriff auf den SMC: keine Temperaturen und Lüfter", "No access to the SMC: no temperatures or fans");
            return new SourceStatus(SourceName, SourceState.Limited, message);
        }

        var hint = cpuPowerFrozen
            ? T("macOS 27 gibt die CPU-Leistung nicht mehr frei; Systemleistung und GPU bleiben verfügbar.",
                "macOS 27 no longer gives out the CPU power; system power and GPU stay available.")
            : null;
        var count = sensorCount == 1 ? T("1 Sensor", "1 sensor") : F("{0} Sensoren", "{0} sensors", sensorCount);
        return new SourceStatus(SourceName, SourceState.Full, count, hint);
    }
}
