using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Models;
using AvaloniaTrayIcon = Avalonia.Controls.TrayIcon;

namespace ThixSense.Tray;

/// <summary>
/// A value as a tray / menu bar icon (TraySettings.ShowValueIcons): the number of the sensor – short enough for 16 px ("54", "4,8", "1,2k") – in
/// white on a rounded square in the data colour of its kind, drawn at run time. The tooltip names the sensor and its value.
/// </summary>
internal static class TrayValueIcon
{
    /// <summary>The size the icons are drawn in (the system scales them down to 16 or 20 px).</summary>
    public const int Size = 32;

    /// <summary>
    /// The number of a value in at most four characters: "54" (°C or °F), "45" (%), "4,8" (GHz), "1,2k" (U/min), "12M" (MB/s), "2h" / "45m" / "30s"
    /// (a time), "512G" / "35T" (GB of a drive), "980M" / "15G" (MB of graphics memory).
    /// </summary>
    public static string ShortText(SensorKind kind, double value)
    {
        if (!double.IsFinite(value))
        {
            return "–";
        }

        var shown = SensorFormat.FromBase(kind, value);
        return kind switch
        {
            SensorKind.Clock when shown >= 1000 => (shown / 1000).ToString("0.0", Culture),
            SensorKind.Throughput => Rate(shown),
            SensorKind.TimeSpan => Time(shown),
            SensorKind.Data => DataSize(shown, ["G", "T", "P"]),
            SensorKind.SmallData => DataSize(shown, ["M", "G", "T"]),
            SensorKind.Voltage => shown.ToString(Math.Abs(shown) < 10 ? "0.00" : "0", Culture),
            SensorKind.Power or SensorKind.Current when Math.Abs(shown) < 10 => shown.ToString("0.0", Culture),
            _ when Math.Abs(shown) >= 10_000 => (shown / 1000).ToString("0", Culture) + "k",
            _ when Math.Abs(shown) >= 1000 => (shown / 1000).ToString("0.0", Culture) + "k",
            _ => Math.Round(shown).ToString("0", Culture),
        };
    }

    /// <summary>A time in seconds: "45s", "12m", "1,5h" (below ten hours), "14h", "5d".</summary>
    private static string Time(double seconds)
    {
        var value = Math.Abs(seconds);
        return value switch
        {
            < 60 => $"{value:0}s",
            < 3600 => $"{Math.Floor(value / 60):0}m",
            < 36_000 => (Math.Floor(value / 360) / 10).ToString("0.#", Culture) + "h",
            < 360_000 => $"{Math.Floor(value / 3600):0}h",
            _ => $"{Math.Floor(value / 86_400):0}d",
        };
    }

    /// <summary>A size in its unit, the next one from 1000 on (1 = 1024 of the one before): "512G", "9,6G", "35T".</summary>
    private static string DataSize(double size, string[] units)
    {
        var value = Math.Abs(size);
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return (value < 10 ? value.ToString("0.#", Culture) : value.ToString("0", Culture)) + units[unit];
    }

    /// <summary>The icon of a value: the square in the colour of the palette index, the number in white.</summary>
    public static RenderTargetBitmap Draw(string text, int colorIndex, int size = Size)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using var context = bitmap.CreateDrawingContext();
        DrawInto(context, new Rect(0, 0, size, size), text, colorIndex);
        return bitmap;
    }

    /// <summary>The icon as a PNG.</summary>
    public static byte[] Png(string text, int colorIndex, int size = Size)
    {
        using var bitmap = Draw(text, colorIndex, size);
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Several icons side by side (the picture of docs/images).</summary>
    public static byte[] StripPng(IReadOnlyList<(string Text, int ColorIndex)> icons, int size = 64, int gap = 12)
    {
        var width = Math.Max(size, icons.Count * size + (icons.Count - 1) * gap);
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, size), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            for (var index = 0; index < icons.Count; index++)
            {
                DrawInto(context, new Rect(index * (size + gap), 0, size, size), icons[index].Text, icons[index].ColorIndex);
            }
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }

    public static WindowIcon Icon(string text, int colorIndex) => new(new MemoryStream(Png(text, colorIndex)));

    private static void DrawInto(DrawingContext context, Rect box, string text, int colorIndex)
    {
        // the deeper shade of the palette (the one meant for dark mode) carries white text best
        var fill = DataColors.Brush(colorIndex, dark: true);
        var radius = box.Width * 0.22;
        context.DrawRectangle(fill, null, box, radius, radius);
        var white = DataColors.LabelOnFill(dark: true);
        var typeface = new Typeface(MatTheme.UiFont(), FontStyle.Normal, FontWeight.Bold);
        var fontSize = box.Height * 0.66;
        FormattedText formatted;
        do
        {
            formatted = new FormattedText(text, Culture, FlowDirection.LeftToRight, typeface, fontSize, white);
            fontSize -= 0.5;
        }
        while (formatted.Width > box.Width * 0.9 && fontSize > 6);

        context.DrawText(formatted, new Point(box.X + (box.Width - formatted.Width) / 2, box.Y + (box.Height - formatted.Height) / 2));
    }

    private static string Rate(double bytesPerSecond)
    {
        string[] units = ["", "K", "M", "G"];
        var value = Math.Abs(bytesPerSecond);
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return (value < 10 && unit > 0 ? value.ToString("0.0", Culture) : value.ToString("0", Culture)) + units[unit];
    }
}

/// <summary>
/// The value icons in the tray / menu bar: one Avalonia tray icon per sensor "im Infobereich" (at most four, SensorPreferenceService.TraySensors)
/// beside the icon of the app, drawn again only when its number changed; a click opens the sensor in the window. Off: the icons go.
/// </summary>
internal sealed class TrayValueIcons : IDisposable
{
    private readonly Application _app;
    private readonly Action<string> _open;
    private readonly List<Entry> _entries = [];
    private readonly IDisposable? _host;

    public TrayValueIcons(Application app, Action<string> open)
    {
        _app = app;
        _open = open;
        _host = OperatingSystem.IsLinux() ? MatTrayHost.Watch(AnnounceAgain) : null;
    }

    /// <summary>What the icons show now: the sensor, the number and the tooltip (tests).</summary>
    public IReadOnlyList<(string Key, string Text, string ToolTip)> Shown => _entries.Select(entry => (entry.Key, entry.Text, entry.Icon.ToolTipText ?? "")).ToList();

    /// <summary>How often an icon was drawn (tests: an unchanged number is not drawn again).</summary>
    public int Draws { get; private set; }

    /// <summary>Shows the icons of the tray sensors with their values now (none when <paramref name="enabled"/> is off).</summary>
    public void Update(bool enabled)
    {
        var snapshot = SensorHub.Current;
        var sensors = enabled ? SensorPreferenceService.TraySensors(snapshot.Catalog) : [];
        while (_entries.Count > sensors.Count)
        {
            Remove(_entries[^1]);
        }

        for (var index = 0; index < sensors.Count; index++)
        {
            var sensor = sensors[index];
            if (index == _entries.Count)
            {
                _entries.Add(Add());
            }

            var entry = _entries[index];
            var value = snapshot.ValueOf(sensor.Key);
            var text = value is { } number ? TrayValueIcon.ShortText(sensor.Kind, number) : "–";
            var color = Texts.ColorOf(sensor.Kind);
            entry.Key = sensor.Key;
            if (entry.Text != text || entry.Color != color)
            {
                entry.Icon.Icon = TrayValueIcon.Icon(text, color);
                entry.Text = text;
                entry.Color = color;
                Draws++;
            }

            entry.Icon.ToolTipText = $"{SensorPreferenceService.DisplayName(sensor)}: {(value is { } shown ? SensorFormat.Value(sensor, shown) : "–")}";
        }
    }

    public void Dispose()
    {
        _host?.Dispose();
        foreach (var entry in _entries.ToList())
        {
            Remove(entry);
        }
    }

    /// <summary>The panel of a Linux desktop started anew and knows no icon (MatDesktop's MatTray does the same for the icon of the app).</summary>
    private void AnnounceAgain()
    {
        foreach (var entry in _entries)
        {
            entry.Icon.IsVisible = false;
            entry.Icon.IsVisible = true;
        }
    }

    private Entry Add()
    {
        var icon = new AvaloniaTrayIcon { IsVisible = true };
        var entry = new Entry(icon);
        icon.Clicked += (_, _) => _open(entry.Key);
        if (AvaloniaTrayIcon.GetIcons(_app) is { } icons)
        {
            icons.Add(icon);
        }
        else
        {
            AvaloniaTrayIcon.SetIcons(_app, [icon]);
        }

        return entry;
    }

    private void Remove(Entry entry)
    {
        entry.Icon.IsVisible = false;
        AvaloniaTrayIcon.GetIcons(_app)?.Remove(entry.Icon);
        entry.Icon.Dispose();
        _entries.Remove(entry);
    }

    private sealed class Entry(AvaloniaTrayIcon icon)
    {
        public AvaloniaTrayIcon Icon { get; } = icon;

        public string Key { get; set; } = "";

        public string Text { get; set; } = "";

        public int Color { get; set; } = -1;
    }
}
