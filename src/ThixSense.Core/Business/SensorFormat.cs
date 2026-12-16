using System.Globalization;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// The values for people: German numbers ("65,3 W", "4.812 MHz"), sensible decimals per kind, the unit of the kind – temperatures in °C or °F
/// (setting <see cref="AppSettings.TemperatureUnit"/>), data rates scaled (B/s … GB/s). Values, thresholds and logs stay in the base unit
/// (<see cref="SensorUnits.BaseUnit"/>); <see cref="ToBase(SensorKind, double)"/> / <see cref="FromBase(SensorKind, double)"/> convert what a person
/// types or sees. Also the German names of kinds, hardware kinds and roles.
/// </summary>
public static class SensorFormat
{
    /// <summary>German numbers for the CSV of a log with a decimal comma (a file: fixed, whatever the program speaks).</summary>
    public static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>The culture of the values a person reads (MatDesktop's choice at the start: German "65,3 W", English with the region of the system).</summary>
    public static CultureInfo Culture => CultureInfo.DefaultThreadCurrentCulture ?? CultureInfo.CurrentCulture;

    /// <summary>From this many hours on a duration shows only its hours ("12.648 Std.").</summary>
    private const int LongDurationHours = 100;

    /// <summary>The longest duration shown (about 3 000 years; more is a broken value, not a time).</summary>
    private const double MaxDurationSeconds = 1e11;

    /// <summary>A factor this large and whole is a count (power cycles, unsafe shutdowns, charge cycles): shown without "×".</summary>
    private const double CountFrom = 100;

    private static readonly string[] RateUnits = ["B/s", "KB/s", "MB/s", "GB/s"];

    /// <summary>"54 °C" (or "129 °F"), "4.812 MHz", "65,3 W", "1,250 V", "1.250 U/min", "12,4 MB/s", "45 %", "15,9 GB" – in the unit of the settings.</summary>
    public static string Value(SensorInfo sensor, double value) => Value(sensor.Kind, value, CurrentUnit);

    /// <summary>A value of a kind in the unit of the settings.</summary>
    public static string Value(SensorKind kind, double value) => Value(kind, value, CurrentUnit);

    /// <summary>A value of a kind with the temperature unit given (tests, other computers' settings).</summary>
    public static string Value(SensorKind kind, double value, TemperatureUnit unit)
    {
        if (!double.IsFinite(value))
        {
            return "–";
        }

        return kind switch
        {
            SensorKind.Temperature => Number(FromBase(kind, value, unit), "0") + " " + TemperatureSymbol(unit),
            SensorKind.Throughput => Rate(value),
            SensorKind.TimeSpan => Duration(value),
            SensorKind.Data when Math.Abs(value) >= 1024 => Number(value / 1024, "0.00") + " TB",
            SensorKind.SmallData when Math.Abs(value) >= 10_240 => Number(value / 1024, "0.0") + " GB",
            SensorKind.Factor when IsCount(value) => Number(value, "#,##0"),
            _ => Number(value, Decimals(kind, value)) + " " + Unit(kind, unit),
        };
    }

    /// <summary>
    /// A value in the unit that <paramref name="reference"/> is shown in: the current value, minimum, maximum and average of one row share their
    /// unit ("0,4 MB/s" beside "120,3 MB/s", not "412 KB/s"). Only the scaled kinds (throughput, data, small data) differ from
    /// <see cref="Value(SensorKind, double)"/>; temperatures follow the setting.
    /// </summary>
    public static string ValueScaled(SensorKind kind, double value, double reference)
    {
        if (!double.IsFinite(value))
        {
            return "–";
        }

        var largest = Math.Abs(double.IsFinite(reference) ? reference : value);
        switch (kind)
        {
            case SensorKind.Throughput:
                var unit = 0;
                var scaled = largest;
                while (scaled >= 1024 && unit < RateUnits.Length - 1)
                {
                    scaled /= 1024;
                    unit++;
                }

                var shown = value / Math.Pow(1024, unit);
                var format = unit == 0 || Math.Abs(shown) >= 100 ? "0" : "0.0";
                return Number(shown, format) + " " + RateUnits[unit];
            case SensorKind.Data when largest >= 1024:
                return Number(value / 1024, "0.00") + " TB";
            case SensorKind.Data:
                return Number(value, "#,##0.0") + " GB";
            case SensorKind.SmallData when largest >= 10_240:
                return Number(value / 1024, "0.0") + " GB";
            case SensorKind.SmallData:
                return Number(value, "#,##0") + " MB";
            default:
                return Value(kind, value, CurrentUnit);
        }
    }

    /// <summary>Only the number of a value, without the unit ("54", "65,3"): the columns of a table whose header names the unit.</summary>
    public static string Number(SensorKind kind, double value, TemperatureUnit unit) =>
        double.IsFinite(value) ? Number(FromBase(kind, value, unit), Decimals(kind, value)) : "–";

    /// <summary>The unit a kind is shown in with the settings of this computer ("°C" or "°F", "MHz", "U/min", "B/s" …).</summary>
    public static string Unit(SensorKind kind) => Unit(kind, CurrentUnit);

    public static string Unit(SensorKind kind, TemperatureUnit unit) => kind switch
    {
        SensorKind.Temperature => TemperatureSymbol(unit),
        SensorKind.Fan => T("U/min", "RPM"),
        _ => SensorUnits.BaseUnit(kind),
    };

    /// <summary>What a person typed in the shown unit (°F when set) into the base unit (°C); every other kind stays as it is.</summary>
    public static double ToBase(SensorKind kind, double shown) => ToBase(kind, shown, CurrentUnit);

    public static double ToBase(SensorKind kind, double shown, TemperatureUnit unit) =>
        kind == SensorKind.Temperature && unit == TemperatureUnit.Fahrenheit ? (shown - 32) * 5 / 9 : shown;

    /// <summary>A base value (°C) into the shown unit (°F when set); every other kind stays as it is.</summary>
    public static double FromBase(SensorKind kind, double value) => FromBase(kind, value, CurrentUnit);

    public static double FromBase(SensorKind kind, double value, TemperatureUnit unit) =>
        kind == SensorKind.Temperature && unit == TemperatureUnit.Fahrenheit ? value * 9 / 5 + 32 : value;

    /// <summary>"12,4 MB/s" (1 KB = 1024 B, like the sizes of Explorer and Finder).</summary>
    public static string Rate(double bytesPerSecond)
    {
        var value = Math.Abs(bytesPerSecond);
        var unit = 0;
        while (value >= 1024 && unit < RateUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var format = unit == 0 ? "0" : value >= 100 ? "0" : "0.0";
        return (bytesPerSecond < 0 ? "−" : "") + value.ToString(format, Culture) + " " + RateUnits[unit];
    }

    /// <summary>
    /// "45 s", "12 Min.", "2 Std. 5 Min." – from 100 hours on only the hours, grouped ("12.648 Std.": the operating hours of a drive, as SMART
    /// tools show them).
    /// </summary>
    public static string Duration(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return "–";
        }

        var span = System.TimeSpan.FromSeconds(Math.Clamp(seconds, 0, MaxDurationSeconds));
        return span.TotalSeconds < 60 ? $"{span.TotalSeconds:0} s"
            : span.TotalMinutes < 60 ? F("{0} Min.", "{0} min", (int)span.TotalMinutes)
            : span.TotalHours < LongDurationHours ? F("{0} Std. {1} Min.", "{0} h {1} min", (int)span.TotalHours, span.Minutes)
            : Number(Math.Floor(span.TotalHours), "#,##0") + T(" Std.", " h");
    }

    /// <summary>"Temperatur", "Auslastung", "Takt" …</summary>
    public static string KindName(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => T("Temperatur", "Temperature"),
        SensorKind.Load => T("Auslastung", "Load"),
        SensorKind.Clock => T("Takt", "Clock"),
        SensorKind.Power => T("Leistung", "Power"),
        SensorKind.Voltage => T("Spannung", "Voltage"),
        SensorKind.Current => T("Strom", "Current"),
        SensorKind.Fan => T("Lüfter", "Fan"),
        SensorKind.Flow => T("Durchfluss", "Flow"),
        SensorKind.Control => T("Steuerung", "Control"),
        SensorKind.Level => T("Füllstand", "Level"),
        SensorKind.Data or SensorKind.SmallData => T("Datenmenge", "Data"),
        SensorKind.Throughput => T("Datenrate", "Data rate"),
        SensorKind.Energy => T("Energie", "Energy"),
        SensorKind.Frequency => T("Frequenz", "Frequency"),
        SensorKind.Factor => T("Faktor", "Factor"),
        SensorKind.TimeSpan => T("Zeit", "Time"),
        SensorKind.Humidity => T("Luftfeuchtigkeit", "Humidity"),
        _ => T("Lautstärke", "Noise"),
    };

    /// <summary>"Prozessor", "Grafikkarte", "Arbeitsspeicher" …</summary>
    public static string HardwareKindName(HardwareKind kind) => kind switch
    {
        HardwareKind.System => "System",
        HardwareKind.Cpu => T("Prozessor", "Processor"),
        HardwareKind.Gpu => T("Grafikkarte", "Graphics card"),
        HardwareKind.Memory => T("Arbeitsspeicher", "Memory"),
        HardwareKind.Motherboard => T("Mainboard", "Motherboard"),
        HardwareKind.Controller => "Controller",
        HardwareKind.Storage => T("Laufwerk", "Drive"),
        HardwareKind.Network => T("Netzwerk", "Network"),
        HardwareKind.Battery => T("Akku", "Battery"),
        HardwareKind.Cooler => T("Kühlung", "Cooling"),
        _ => T("Netzteil", "Power supply"),
    };

    /// <summary>"CPU-Temperatur", "GPU-Last" … (empty for <see cref="SensorRole.None"/>).</summary>
    public static string RoleName(SensorRole role) => role switch
    {
        SensorRole.CpuTemperature => T("CPU-Temperatur", "CPU temperature"),
        SensorRole.CpuLoad => T("CPU-Last", "CPU load"),
        SensorRole.CpuPower => T("CPU-Leistung", "CPU power"),
        SensorRole.CpuClock => T("CPU-Takt", "CPU clock"),
        SensorRole.GpuTemperature => T("GPU-Temperatur", "GPU temperature"),
        SensorRole.GpuLoad => T("GPU-Last", "GPU load"),
        SensorRole.GpuPower => T("GPU-Leistung", "GPU power"),
        SensorRole.GpuMemoryLoad => T("Grafikspeicher belegt", "GPU memory used"),
        SensorRole.MemoryLoad => T("Arbeitsspeicher-Last", "Memory load"),
        SensorRole.MemoryUsed => T("Arbeitsspeicher belegt", "Memory used"),
        SensorRole.DriveTemperature => T("Laufwerkstemperatur", "Drive temperature"),
        SensorRole.DriveActivity => T("Laufwerksaktivität", "Drive activity"),
        SensorRole.NetworkDownload => "Download",
        SensorRole.NetworkUpload => "Upload",
        SensorRole.BatteryCharge => T("Akkuladung", "Battery charge"),
        SensorRole.BatteryPower => T("Akkuleistung", "Battery power"),
        SensorRole.FanSpeed => T("Lüfterdrehzahl", "Fan speed"),
        SensorRole.SystemPower => T("Systemleistung", "System power"),
        SensorRole.MotherboardTemperature => T("Mainboard-Temperatur", "Motherboard temperature"),
        _ => "",
    };

    /// <summary>The kind of the sensors of a role (the unit of an alert by role).</summary>
    public static SensorKind KindOf(SensorRole role) => role switch
    {
        SensorRole.CpuTemperature or SensorRole.GpuTemperature or SensorRole.DriveTemperature or SensorRole.MotherboardTemperature => SensorKind.Temperature,
        SensorRole.CpuPower or SensorRole.GpuPower or SensorRole.BatteryPower or SensorRole.SystemPower => SensorKind.Power,
        SensorRole.CpuClock => SensorKind.Clock,
        SensorRole.MemoryUsed => SensorKind.Data,
        SensorRole.NetworkDownload or SensorRole.NetworkUpload => SensorKind.Throughput,
        SensorRole.BatteryCharge => SensorKind.Level,
        SensorRole.FanSpeed => SensorKind.Fan,
        _ => SensorKind.Load,
    };

    private static TemperatureUnit CurrentUnit => SettingsService.Get().TemperatureUnit;

    private static string TemperatureSymbol(TemperatureUnit unit) => unit == TemperatureUnit.Fahrenheit ? "°F" : "°C";

    /// <summary>The decimals of a kind: what a person can read and compare at a glance.</summary>
    private static string Decimals(SensorKind kind, double value) => kind switch
    {
        SensorKind.Temperature or SensorKind.Clock or SensorKind.Fan or SensorKind.Energy or SensorKind.Humidity => "#,##0",
        SensorKind.Load or SensorKind.Level or SensorKind.Control => Math.Abs(value) < 10 ? "0.0" : "0",
        SensorKind.Voltage => "0.000",
        SensorKind.Current => "0.00",
        SensorKind.SmallData => "#,##0",
        SensorKind.Factor => "#,##0.##",
        _ => "#,##0.0",
    };

    /// <summary>A factor that is really a count: whole and at least <see cref="CountFrom"/> ("145.192", not "145192 ×"); ratios keep "1,02 ×".</summary>
    private static bool IsCount(double value) => Math.Abs(value) >= CountFrom && value == Math.Floor(value);

    private static string Number(double value, string format)
    {
        var text = value.ToString(format, Culture);
        return text is "-0" or "-0,0" or "-0,00" or "-0,000" or "-0.0" or "-0.00" or "-0.000" ? text[1..] : text;
    }
}
