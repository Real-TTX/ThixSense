using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using ThixSense.Core.Models;

namespace ThixSense.Controls;

/// <summary>
/// The colours of the DATA (the series of a chart, the sparklines of the sensors), read from <see cref="DataPalette"/> in Core: the validated
/// palette, light and dark stepped apart. The chrome never uses them; it takes MatDesktop's theme. Brushes are made once per colour and mode.
/// </summary>
internal static class DataColors
{
    private static readonly Dictionary<(int, bool, byte), ImmutableSolidColorBrush> Cache = [];
    private static readonly IReadOnlyList<PaletteColor> Palette = DataPalette.Colors;
    private static readonly Dictionary<(int, bool), ImmutableLinearGradientBrush> Fades = [];

    /// <summary>Whether the app shows dark right now (the theme variant that is in effect).</summary>
    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>How many colours the palette has (a chart takes at most so many series).</summary>
    public static int Count => Palette.Count;

    public static Color Of(int index, bool dark) => FromHex(dark ? DataPalette.Get(index).Dark : DataPalette.Get(index).Light);

    /// <summary>The full colour (lines, markers, a dot) of a palette index.</summary>
    public static IBrush Brush(int index, bool? dark = null) => Get(index, dark ?? IsDark, 255);

    /// <summary>A soft fill of the colour (the background of a card): the colour at low opacity over the surface.</summary>
    public static IBrush Soft(int index, bool? dark = null) => Get(index, dark ?? IsDark, (dark ?? IsDark) ? (byte)70 : (byte)46);

    /// <summary>
    /// The area under a line: the colour fading from a soft tint at the top of the area to nothing at its bottom (the area of a chart, the
    /// sparklines), so a large area stays calm in light and dark.
    /// </summary>
    public static IBrush Fade(int index, bool? dark = null)
    {
        var isDark = dark ?? IsDark;
        if (!Fades.TryGetValue((index, isDark), out var brush))
        {
            var color = Of(index, isDark);
            brush = new ImmutableLinearGradientBrush(
                [
                    new ImmutableGradientStop(0, new Color(isDark ? (byte)96 : (byte)72, color.R, color.G, color.B)),
                    new ImmutableGradientStop(1, new Color(isDark ? (byte)8 : (byte)10, color.R, color.G, color.B)),
                ],
                startPoint: new RelativePoint(0, 0, RelativeUnit.Relative),
                endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
            Fades[(index, isDark)] = brush;
        }

        return brush;
    }

    /// <summary>The colour of text on a full fill of the palette.</summary>
    public static IBrush LabelOnFill(bool? dark = null) => new ImmutableSolidColorBrush(FromHex((dark ?? IsDark) ? DataPalette.LabelOnDarkFill : DataPalette.LabelOnLightFill));

    private static ImmutableSolidColorBrush Get(int index, bool dark, byte alpha)
    {
        if (!Cache.TryGetValue((index, dark, alpha), out var brush))
        {
            var color = Of(index, dark);
            brush = new ImmutableSolidColorBrush(new Color(alpha, color.R, color.G, color.B));
            Cache[(index, dark, alpha)] = brush;
        }

        return brush;
    }

    /// <summary>"#rrggbb" of the palette in Core.</summary>
    private static Color FromHex(string hex) =>
        new(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
}
