using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The internal battery from AppleSmartBattery: charge, discharge and charge power, voltage, current, temperature, wear, cycles, energy left and the
/// time left on battery. Read every 5 s (the gauge itself updates slowly); the ticks in between repeat the last values. Desktops have none.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class BatterySensors : IMacSensorGroup
{
    private static readonly TimeSpan ReadInterval = TimeSpan.FromSeconds(5);

    private BatteryState? _last;
    private long _lastReadTimestamp;
    private bool _hasBattery;

    public string Area => "battery";

    public void Discover(MacCatalogBuilder catalog)
    {
        _last = BatteryReader.Read();
        _lastReadTimestamp = Stopwatch.GetTimestamp();
        _hasBattery = _last is not null;
        if (_last is null)
        {
            return;
        }

        catalog.HasBattery = true;
        const string battery = MacCatalogBuilder.BatteryKey;
        catalog.AddSensor("battery/charge", battery, T("Ladung", "Charge"), SensorKind.Level);
        catalog.AddSensor("battery/wear", battery, T("Verschleiß", "Wear"), SensorKind.Level);
        catalog.AddSensor("battery/temperature", battery, T("Temperatur", "Temperature"), SensorKind.Temperature);
        catalog.AddSensor("battery/power", battery, T("Entladeleistung", "Discharge power"), SensorKind.Power);
        catalog.AddSensor("battery/charging-power", battery, T("Ladeleistung", "Charge power"), SensorKind.Power);
        catalog.AddSensor("battery/voltage", battery, T("Spannung", "Voltage"), SensorKind.Voltage);
        catalog.AddSensor("battery/current", battery, T("Strom", "Current"), SensorKind.Current);
        catalog.AddSensor("battery/remaining", battery, T("Restenergie", "Remaining energy"), SensorKind.Energy);
        catalog.AddSensor("battery/cycles", battery, T("Ladezyklen", "Charge cycles"), SensorKind.Factor);
        catalog.AddSensor("battery/time", battery, T("Restlaufzeit", "Time remaining"), SensorKind.TimeSpan);
    }

    public void Poll(MacTick tick)
    {
        if (!_hasBattery)
        {
            return;
        }

        if (Stopwatch.GetElapsedTime(_lastReadTimestamp, tick.Timestamp) >= ReadInterval || tick.AfterSleep)
        {
            _last = BatteryReader.Read();
            _lastReadTimestamp = tick.Timestamp;
        }

        if (_last is not { } battery)
        {
            return;
        }

        tick.Set("battery/charge", battery.ChargePercent);
        tick.Set("battery/wear", 100 - battery.HealthPercent);
        tick.Set("battery/temperature", battery.Temperature);
        tick.Set("battery/power", battery.DischargePower);
        tick.Set("battery/charging-power", battery.ChargePower);
        tick.Set("battery/voltage", battery.Voltage);
        tick.Set("battery/current", battery.Current);
        tick.Set("battery/remaining", battery.RemainingEnergyMwh);
        tick.Set("battery/cycles", battery.CycleCount);
        tick.Set("battery/time", battery.MinutesRemaining * 60.0);
    }

    public void Dispose()
    {
    }
}
