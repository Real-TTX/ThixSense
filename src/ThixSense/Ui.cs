using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using ThixSense.Core.Infrastructure;

namespace ThixSense;

/// <summary>
/// Small helpers for code-built UI: the app icon and logo, the UI thread, opening addresses, texts of times and sizes.
/// Colours, sizes and named looks are MatDesktop's (<c>control.Use(property, "Mat.TextMuted")</c>,
/// <c>control.Themed("MatButton.Primary")</c>), icons are <c>MatIcon</c> with the name of the sprite.
/// </summary>
internal static partial class Ui
{
    private static WindowIcon? _appIcon;
    private static Bitmap? _logo;

    /// <summary>The icon of every window of ThixSense (the task bar, Alt+Tab): MatThemeOptions.Icon gives it to every MatWindow.</summary>
    public static WindowIcon AppIcon => _appIcon ??= new WindowIcon(AssetLoader.Open(new Uri("avares://ThixSense/Assets/thixsense.ico")));

    /// <summary>The logo (the mark of the app), for the title bar and the header of the setup.</summary>
    public static Bitmap Logo => _logo ??= new Bitmap(AssetLoader.Open(new Uri("avares://ThixSense/Assets/logo-256.png")));

    /// <summary>
    /// A named look of MatDesktop (a control theme such as "MatButton.Primary" or "MatChoiceRow") for
    /// an object initializer; anywhere else <c>control.Themed(key)</c>. A control theme is the same in light and dark.
    /// </summary>
    public static ControlTheme Theme(string key) =>
        Application.Current!.TryGetResource(key, null, out var value) && value is ControlTheme theme
            ? theme
            : throw new InvalidOperationException($"The control theme {key} is missing (MatDesktop/Themes/Controls.axaml).");

    /// <summary>Runs the action on the UI thread (events of the business layer come from any thread).</summary>
    public static void Post(Action action) => Dispatcher.UIThread.Post(action);

    /// <summary>Runs work that reads or writes files off the UI thread, nobody waiting for it; what goes wrong is logged (<paramref name="what"/>).</summary>
    public static void RunInBackground(string what, Action work) => _ = Task.Run(() =>
    {
        try
        {
            work();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error($"{what} failed", exception);
        }
    });

    /// <summary>The window that hosts a control (null while it is not shown).</summary>
    public static Window? WindowOf(Control control) => TopLevel.GetTopLevel(control) as Window;

    /// <summary>Digits of equal width (OpenType "tnum"): numbers that change in place do not jitter, columns of numbers line up.</summary>
    public static Avalonia.Media.FontFeatureCollection TabularFigures { get; } = [Avalonia.Media.FontFeature.Parse("tnum")];

    /// <summary>Ctrl on Windows, Cmd on macOS: the modifier of the app's own shortcuts.</summary>
    public static KeyModifiersName CommandKey => OperatingSystem.IsMacOS() ? new("⌘", Avalonia.Input.KeyModifiers.Meta) : new(T("Strg", "Ctrl"), Avalonia.Input.KeyModifiers.Control);

    /// <summary>Tests see what would be opened instead of starting the browser.</summary>
    internal static Action<string>? OpenExternalForTests { get; set; }

    /// <summary>Opens a web address or a folder with the program the system uses for it (browser, Explorer, Finder).</summary>
    public static void OpenExternal(string pathOrUrl)
    {
        if (OpenExternalForTests is { } open)
        {
            open(pathOrUrl);
            return;
        }

        try
        {
            var startInfo = OperatingSystem.IsMacOS()
                ? new System.Diagnostics.ProcessStartInfo("open") { ArgumentList = { pathOrUrl }, UseShellExecute = false }
                : OperatingSystem.IsLinux()
                    ? new System.Diagnostics.ProcessStartInfo("xdg-open") { ArgumentList = { pathOrUrl }, UseShellExecute = false }
                    : new System.Diagnostics.ProcessStartInfo(pathOrUrl) { UseShellExecute = true };
            System.Diagnostics.Process.Start(startInfo)?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warning($"Could not open {pathOrUrl}: {exception.Message}");
        }
    }

    /// <summary>"vor 3 Min." / "14:28" / "Gestern, 17:56" / "12.11., 09:14" / "12.11.2025".</summary>
    public static string FormatTime(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var today = AppClock.Today;
        if (local.Date == today)
        {
            return IsGerman ? local.ToString("HH:mm") : local.ToString("t", Culture);
        }

        if (local.Date == today.AddDays(-1))
        {
            return IsGerman ? $"Gestern, {local:HH:mm}" : "Yesterday, " + local.ToString("t", Culture);
        }

        if (IsGerman)
        {
            return local.Year == today.Year ? local.ToString("dd.MM., HH:mm") : local.ToString("dd.MM.yyyy");
        }

        return local.Year == today.Year ? local.ToString(ShortMonthDay, Culture) + ", " + local.ToString("t", Culture) : local.ToString("d", Culture);
    }

    /// <summary>"Heute, 13:47" or "12.11.2026, 13:47".</summary>
    public static string FormatDateTime(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        if (IsGerman)
        {
            if (local.Date == AppClock.Today)
            {
                return $"Heute, {local:HH:mm}";
            }

            return local.Date == AppClock.Today.AddDays(-1) ? $"Gestern, {local:HH:mm}" : local.ToString("dd.MM.yyyy, HH:mm");
        }

        var time = local.ToString("t", Culture);
        if (local.Date == AppClock.Today)
        {
            return "Today, " + time;
        }

        return local.Date == AppClock.Today.AddDays(-1) ? "Yesterday, " + time : local.ToString("d", Culture) + ", " + time;
    }

    /// <summary>The day and month of the culture with a short month ("Nov 12", "12 Nov"): English only, German writes "12.11.".</summary>
    private static string ShortMonthDay => Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal);

    /// <summary>"0 B", "512 B", "12,3 KB", "4,56 MB", "123 GB", "1,23 TB" (1 KB = 1024 B, as Explorer and Finder count on their drives).</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = Math.Abs(bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var sign = bytes < 0 ? "−" : "";
        if (unit == 0)
        {
            return $"{sign}{value:0} B";
        }

        var format = value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00";
        return sign + value.ToString(format, Culture) + " " + units[unit];
    }

    /// <summary>"+1,20 GB", "−340 MB", "±0 B".</summary>
    public static string FormatDelta(long delta) => delta switch
    {
        > 0 => "+" + FormatSize(delta),
        < 0 => FormatSize(delta),
        _ => "±0 B",
    };

    /// <summary>"1.234.567" (German thousands).</summary>
    public static string FormatCount(long count) => count.ToString("N0", Culture);

    /// <summary>"12,5 %".</summary>
    public static string FormatShare(long part, long whole) =>
        whole <= 0 ? "–" : (100.0 * part / whole).ToString(part * 1000 < whole ? "0.0" : "0.#", Culture) + " %";

    /// <summary>
    /// A number as a person types it in German (the way ThixSense writes numbers: "4.812 MHz", "1.250 U/min"): the thousands dot ("4.500",
    /// "1.250,5"), the decimal comma ("1,25") – and a decimal point ("1.25", "0.500"), which many type out of habit: a dot is the thousands dot
    /// only where it groups three digits ("1.250" is 1250). Spaces and the real minus are fine. In a culture with a decimal point (English
    /// formats: "1,250.5") the comma and the point swap their roles (<see cref="CleanNumber"/>).
    /// </summary>
    public static bool TryParseNumber(string? text, out double value)
    {
        var cleaned = CleanNumber(text);
        if (cleaned.Contains('.') && !cleaned.Contains(',') && !ThousandsGrouped().IsMatch(cleaned))
        {
            cleaned = cleaned.Replace('.', ',');
        }

        return double.TryParse(cleaned, System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowThousands, Core.Business.SensorFormat.German, out value)
               && double.IsFinite(value);
    }

    /// <summary>A whole number as a person types it in German ("3.600" is 3600; "1.5" is no whole number).</summary>
    public static bool TryParseWholeNumber(string? text, out int value)
    {
        var cleaned = CleanNumber(text);
        if (cleaned.Contains('.') && !ThousandsGrouped().IsMatch(cleaned))
        {
            value = 0;
            return false;
        }

        return int.TryParse(cleaned, System.Globalization.NumberStyles.Integer | System.Globalization.NumberStyles.AllowThousands, Core.Business.SensorFormat.German, out value);
    }

    /// <summary>The text without spaces, with the ASCII minus and the German roles of comma and point (swapped where the culture writes a decimal point).</summary>
    private static string CleanNumber(string? text) => SwapForCulture((text ?? "").Trim().Replace(" ", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal)
        .Replace('−', '-'));

    private static string SwapForCulture(string text) => Culture.NumberFormat.NumberDecimalSeparator == "."
        ? string.Concat(text.Select(c => c switch { '.' => ',', ',' => '.', _ => c }))
        : text;

    /// <summary>"4.500", "-1.250.000": digits in groups of three after the first (which is not 0).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^-?[1-9]\d{0,2}(\.\d{3})+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ThousandsGrouped();

    /// <summary>"3 Min. 12 s", "45 s".</summary>
    public static string FormatDuration(TimeSpan duration) => duration.TotalSeconds < 60
        ? $"{Math.Max(0, duration.TotalSeconds):0} s"
        : duration.TotalMinutes < 60
            ? F("{0} Min. {1} s", "{0} min {1} s", (int)duration.TotalMinutes, duration.Seconds)
            : F("{0} Std. {1} Min.", "{0} h {1} min", (int)duration.TotalHours, duration.Minutes);

    /// <summary>Copies a text to the clipboard of the window of <paramref name="control"/>.</summary>
    public static async Task CopyTextAsync(Control control, string text)
    {
        if (TopLevel.GetTopLevel(control)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}

/// <summary>The name and the modifier of the command key of the platform.</summary>
internal sealed record KeyModifiersName(string Name, Avalonia.Input.KeyModifiers Modifier);
