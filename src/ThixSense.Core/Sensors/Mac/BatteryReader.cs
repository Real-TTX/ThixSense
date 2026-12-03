using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The properties of AppleSmartBattery as published (null = not published by this Mac).</summary>
/// <param name="CurrentCapacity">Apple Silicon: percent; Intel: mAh.</param>
/// <param name="MaxCapacity">Apple Silicon: 100 (percent); Intel: mAh.</param>
/// <param name="AmperageMilliamps">Signed, negative while discharging (InstantAmperage, else Amperage).</param>
/// <param name="TemperatureCentidegrees">1/100 °C.</param>
internal sealed record BatteryProperties(bool? IsInstalled, long? CurrentCapacity, long? MaxCapacity, long? RawCurrentCapacityMah, long? RawMaxCapacityMah,
    long? NominalChargeCapacityMah, long? DesignCapacityMah, long? VoltageMillivolts, long? AmperageMilliamps, long? TemperatureCentidegrees,
    long? CycleCount, bool? IsCharging, bool? ExternalConnected, long? TimeRemainingMinutes);

/// <summary>The internal battery in base units (null fields = not published by this Mac).</summary>
/// <param name="ChargePercent">0..100.</param>
/// <param name="HealthPercent">Full charge capacity ÷ design capacity (100 − wear).</param>
/// <param name="Power">W, Voltage × Amperage: positive while charging, negative while discharging.</param>
internal sealed record BatteryState(double? ChargePercent, double? HealthPercent, int? CycleCount, double? Voltage, double? Current, double? Power,
    double? Temperature, double? RemainingCapacityMah, double? FullChargeCapacityMah, double? DesignCapacityMah, bool? IsCharging, bool? ExternalPower,
    int? MinutesRemaining)
{
    /// <summary>The power the battery gives (W, ≥ 0; 0 while it charges or rests).</summary>
    public double? DischargePower => Power is { } power ? Math.Max(0, -power) : null;

    /// <summary>The power the battery takes (W, ≥ 0; 0 while it discharges).</summary>
    public double? ChargePower => Power is { } power ? Math.Max(0, power) : null;

    /// <summary>The energy left (mWh = mAh × V).</summary>
    public double? RemainingEnergyMwh => RemainingCapacityMah * Voltage;

    /// <summary>
    /// The state from the published properties (pure). Units: MaxCapacity ≤ 100 means CurrentCapacity / MaxCapacity are percent (Apple Silicon;
    /// the mAh values are then AppleRawCurrentCapacity, AppleRawMaxCapacity / NominalChargeCapacity), else both are mAh (Intel). Null when there is
    /// no battery: BatteryInstalled = No, or a service whose readings are all 0 (a Mac Studio on macOS 27.2, macmon #145).
    /// </summary>
    public static BatteryState? From(BatteryProperties properties)
    {
        if (properties.IsInstalled == false
            || (properties.MaxCapacity is null or 0 && properties.DesignCapacityMah is null or 0 && properties.VoltageMillivolts is null or 0))
        {
            return null;
        }

        var current = properties.CurrentCapacity;
        var maximum = properties.MaxCapacity;
        var percentScale = maximum is > 0 and <= 100;
        double? charge = current is null || maximum is not > 0 ? null : percentScale ? current.Value : current.Value * 100.0 / maximum.Value;
        double? fullMah = properties.RawMaxCapacityMah ?? properties.NominalChargeCapacityMah ?? (percentScale ? null : maximum);
        double? remainingMah = properties.RawCurrentCapacityMah ?? (percentScale ? null : current);
        double? design = properties.DesignCapacityMah is > 0 ? properties.DesignCapacityMah : null;
        double? health = fullMah is > 0 && design is { } designMah ? Math.Min(100, fullMah.Value * 100 / designMah) : null;
        double? voltage = properties.VoltageMillivolts is > 0 and var millivolts ? millivolts / 1000.0 : null;
        double? amperes = SignedMilliamps(properties.AmperageMilliamps) / 1000.0;
        double? temperature = properties.TemperatureCentidegrees / 100.0;
        var discharging = properties.ExternalConnected == false;
        int? minutes = discharging && properties.TimeRemainingMinutes is > 0 and < 65535 ? (int)properties.TimeRemainingMinutes.Value : null;
        return new BatteryState(
            charge is null ? null : Math.Clamp(charge.Value, 0, 100),
            health,
            properties.CycleCount is >= 0 and < 100_000 ? (int)properties.CycleCount.Value : null,
            voltage,
            amperes,
            voltage * amperes,
            temperature is > 0 and < 100 ? temperature : null,
            remainingMah,
            fullMah,
            design,
            properties.IsCharging,
            properties.ExternalConnected,
            minutes);
    }

    /// <summary>A value that went through an unsigned 32-bit path (4294967xxx) back to a negative number.</summary>
    private static long? SignedMilliamps(long? value) => value is > int.MaxValue and <= uint.MaxValue ? (int)(uint)value.Value : value;
}

/// <summary>
/// AppleSmartBattery (IORegistry, no rights). Each key is copied on its own (IORegistryEntryCreateCFProperty): cheaper than all properties with the
/// big "BatteryData". Desktops have no service.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class BatteryReader
{
    public static BatteryState? Read() => ReadProperties() is { } properties ? BatteryState.From(properties) : null;

    public static BatteryProperties? ReadProperties()
    {
        var service = IORegistry.FirstService("AppleSmartBattery");
        if (service == 0)
        {
            return null;
        }

        try
        {
            long? Number(string key) => IORegistry.PropertyLong(service, key);
            return new BatteryProperties(
                IORegistry.PropertyBool(service, "BatteryInstalled"),
                Number("CurrentCapacity"),
                Number("MaxCapacity"),
                Number("AppleRawCurrentCapacity"),
                Number("AppleRawMaxCapacity"),
                Number("NominalChargeCapacity"),
                Number("DesignCapacity"),
                Number("Voltage"),
                Number("InstantAmperage") ?? Number("Amperage"),
                Number("Temperature"),
                Number("CycleCount"),
                IORegistry.PropertyBool(service, "IsCharging"),
                IORegistry.PropertyBool(service, "ExternalConnected"),
                Number("TimeRemaining"));
        }
        finally
        {
            MacNative.IOObjectRelease(service);
        }
    }
}
