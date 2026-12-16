using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense;

/// <summary>
/// The German words of the model values that only the UI needs (the names of kinds, hardware kinds and roles are in
/// <see cref="SensorFormat"/>: alerts and reports use them too).
/// </summary>
internal static class Texts
{
    /// <summary>"vor 3 Min." / "Heute, 14:28" …</summary>
    public static string Ago(DateTimeOffset value)
    {
        var span = AppClock.UtcNow - value.ToUniversalTime();
        return span.TotalMinutes < 1 ? T("gerade eben", "just now")
            : span.TotalMinutes < 60 ? F("vor {0} Min.", "{0} min ago", (int)span.TotalMinutes)
            : Ui.FormatTime(value);
    }

    /// <summary>A text as the content of a check box or radio button, whose "_" would mark an access key ("WD_BLACK" stays "WD_BLACK").</summary>
    public static string Literal(string text) => text.Replace("_", "__", StringComparison.Ordinal);

    /// <summary>"1 Warnung", "3 Warnungen".</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    public static string CloudState(SyncState state) => state switch
    {
        SyncState.Synced => T("In der Cloud", "In the cloud"),
        SyncState.Pending => T("Wird abgeglichen", "Syncing"),
        _ => T("Nur auf diesem Gerät", "Only on this device"),
    };

    /// <summary>An interval: "250 ms", "2 s", "1 Min.".</summary>
    public static string Interval(int milliseconds) => milliseconds switch
    {
        < 1000 => $"{milliseconds} ms",
        < 60_000 => $"{(milliseconds / 1000.0).ToString("0.#", SensorFormat.Culture)} s",
        _ => $"{(milliseconds / 60_000.0).ToString("0.#", SensorFormat.Culture)} {T("Min.", "min")}",
    };

    /// <summary>"1 Min. 12 s".</summary>
    public static string Duration(double seconds) => Ui.FormatDuration(TimeSpan.FromSeconds(seconds));

    /// <summary>The icon of a hardware kind (MatIcons).</summary>
    public static string HardwareIcon(HardwareKind kind) => kind switch
    {
        HardwareKind.Cpu => "activity",
        HardwareKind.Gpu => "monitor",
        HardwareKind.Memory => "layers",
        HardwareKind.Motherboard or HardwareKind.Controller => "server",
        HardwareKind.Storage => "hard-drive",
        HardwareKind.Network => "network",
        HardwareKind.Battery => "power",
        HardwareKind.Cooler => "refresh",
        HardwareKind.PowerSupply => "plug",
        _ => "info",
    };

    /// <summary>
    /// The colour of the data palette of a kind (DataColors): every sparkline and chart line of a temperature is the same orange, every load the same
    /// blue … – the name or label is always beside it, the colour never stands alone.
    /// </summary>
    public static int ColorOf(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => 1,
        SensorKind.Load or SensorKind.Control or SensorKind.Level => 0,
        SensorKind.Clock or SensorKind.Frequency => 6,
        SensorKind.Power or SensorKind.Energy => 3,
        SensorKind.Voltage or SensorKind.Current => 4,
        SensorKind.Fan or SensorKind.Flow => 2,
        SensorKind.Throughput => 5,
        _ => 7,
    };

    /// <summary>Kinds that live between 0 and 100 % (their sparklines and charts keep that scale).</summary>
    public static bool IsPercent(SensorKind kind) => kind is SensorKind.Load or SensorKind.Control or SensorKind.Level or SensorKind.Humidity;

    /// <summary>The icon of a kind (MatIcons).</summary>
    public static string KindIcon(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "sun",
        SensorKind.Load or SensorKind.Control or SensorKind.Level => "bar-chart",
        SensorKind.Clock or SensorKind.Frequency => "clock",
        SensorKind.Power or SensorKind.Energy or SensorKind.Voltage or SensorKind.Current => "plug",
        SensorKind.Fan or SensorKind.Flow => "refresh",
        SensorKind.Throughput => "arrow-down",
        SensorKind.Data or SensorKind.SmallData => "database",
        _ => "activity",
    };

    /// <summary>
    /// "Sensor" with the name of its hardware: "AMD Ryzen 9 7950X › Core (Tctl/Tdie)" – and its kind when another sensor of the same hardware has the
    /// same name ("NVIDIA GeForce RTX 4080 › GPU-Kern (Temperatur)" beside "… › GPU-Kern (Auslastung)"): the pickers of alerts, the tray and the
    /// compact view never list two entries alike.
    /// </summary>
    public static string SensorPath(SensorInfo sensor, SensorCatalog catalog)
    {
        var name = SensorPreferenceService.DisplayName(sensor);
        var hasTwin = catalog.SensorsOf(sensor.HardwareKey)
            .Any(other => other.Key != sensor.Key && string.Equals(SensorPreferenceService.DisplayName(other), name, StringComparison.CurrentCultureIgnoreCase));
        var shown = hasTwin ? WithKind(name, sensor.Kind) : name;
        return catalog.FindHardware(sensor.HardwareKey) is { } hardware ? $"{hardware.Name} › {shown}" : shown;
    }

    /// <summary>A sensor's name with its kind, to tell it from a sensor of the same name: "GPU-Kern (Temperatur)".</summary>
    public static string WithKind(string name, SensorKind kind) => $"{name} ({SensorFormat.KindName(kind)})";

    /// <summary>The keys of the logged sensors whose hardware has another one of the same name (they are shown <see cref="WithKind"/>).</summary>
    public static HashSet<string> Twins(IEnumerable<LoggedSensor> sensors) =>
        sensors.GroupBy(sensor => (sensor.Hardware, Name: sensor.Name.ToUpperInvariant())).Where(group => group.Count() > 1)
            .SelectMany(group => group).Select(sensor => sensor.Key).ToHashSet();

    /// <summary>The words of the source's state ("Alle Sensoren", "Eingeschränkt", "Keine Sensoren").</summary>
    public static string SourceStateName(SourceState state) => state switch
    {
        SourceState.Full => T("Alle Sensoren", "All sensors"),
        SourceState.Limited => T("Eingeschränkt", "Limited"),
        _ => T("Keine Sensoren", "No sensors"),
    };

    /// <summary>"Aus", "Jede Minute", "Alle 5 Minuten".</summary>
    public static string ShareStatusName(int minutes) => minutes switch
    {
        0 => T("Aus", "Off"),
        1 => T("Jede Minute", "Every minute"),
        _ => F("Alle {0} Minuten", "Every {0} minutes", minutes),
    };
}
