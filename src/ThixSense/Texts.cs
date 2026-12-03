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
        return span.TotalMinutes < 1 ? "gerade eben"
            : span.TotalMinutes < 60 ? $"vor {(int)span.TotalMinutes} Min."
            : Ui.FormatTime(value);
    }

    /// <summary>"1 Warnung", "3 Warnungen".</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    public static string CloudState(SyncState state) => state switch
    {
        SyncState.Synced => "In der Cloud",
        SyncState.Pending => "Wird abgeglichen",
        _ => "Nur auf diesem Gerät",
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

    /// <summary>The words of the source's state ("Alle Sensoren", "Eingeschränkt", "Keine Sensoren").</summary>
    public static string SourceStateName(SourceState state) => state switch
    {
        SourceState.Full => "Alle Sensoren",
        SourceState.Limited => "Eingeschränkt",
        _ => "Keine Sensoren",
    };

    /// <summary>"Aus", "Jede Minute", "Alle 5 Minuten".</summary>
    public static string ShareStatusName(int minutes) => minutes switch
    {
        0 => "Aus",
        1 => "Jede Minute",
        _ => $"Alle {minutes} Minuten",
    };
}
