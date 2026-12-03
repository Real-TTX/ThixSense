using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ThixSense.Controls;

/// <summary>
/// The history of one value as a small line without axes (a row of the sensor table, a tile of the overview, the compact view): the values
/// evenly sampled down to what the width can show, a soft area under the line, the colour of the data palette (<see cref="DataColors"/>).
/// A new set of values only draws again – it never lays out the page anew, so hundreds of them update cheaply.
/// </summary>
public sealed class Sparkline : Control
{
    /// <summary>How many points a sparkline keeps at most (more would be more than its pixels).</summary>
    public const int MaxPoints = 120;

    private double[] _values = [];

    public Sparkline()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    /// <summary>The palette index of the line.</summary>
    public int ColorIndex { get; set; }

    /// <summary>The soft area under the line.</summary>
    public bool ShowArea { get; set; } = true;

    /// <summary>The width of the line.</summary>
    public double Thickness { get; set; } = 1.5;

    /// <summary>A fixed bottom of the scale (0 for a load), else the lowest value.</summary>
    public double? Floor { get; set; }

    /// <summary>A fixed top of the scale (100 for a load), else the highest value.</summary>
    public double? Ceiling { get; set; }

    /// <summary>The values shown, oldest first (tests).</summary>
    public IReadOnlyList<double> Values => _values;

    /// <summary>Takes the history of a sensor (time, value), oldest first.</summary>
    public void SetValues(IReadOnlyList<(DateTimeOffset Time, double Value)> history)
    {
        var count = Math.Min(history.Count, MaxPoints);
        var values = count == _values.Length ? _values : new double[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = history[count == history.Count ? index : (int)Math.Round(index * (history.Count - 1.0) / (count - 1))].Value;
        }

        _values = values;
        InvalidateVisual();
    }

    /// <summary>Takes plain values, oldest first.</summary>
    public void SetValues(IReadOnlyList<double> values)
    {
        var count = Math.Min(values.Count, MaxPoints);
        var copy = new double[count];
        for (var index = 0; index < count; index++)
        {
            copy[index] = values[count == values.Count ? index : (int)Math.Round(index * (values.Count - 1.0) / (count - 1))];
        }

        _values = copy;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var finite = _values.Where(double.IsFinite).ToList();
        if (finite.Count < 2 || Bounds.Width < 4 || Bounds.Height < 4)
        {
            return;
        }

        var low = Floor ?? finite.Min();
        var high = Ceiling ?? finite.Max();
        if (Floor is null && Ceiling is null)
        {
            // a little room above and below: a flat line stands in the middle, a moving one never touches the edges
            var pad = Math.Max((high - low) * 0.12, Math.Max(Math.Abs(high) * 0.02, 1e-6));
            low -= pad;
            high += pad;
        }

        high = Math.Max(high, Math.Max(finite.Max(), low + 1e-6));
        low = Math.Min(low, finite.Min());
        var inset = Thickness;
        var height = Bounds.Height - inset * 2;
        var step = (Bounds.Width - inset * 2) / (_values.Length - 1);
        var points = new Point[_values.Length];
        for (var index = 0; index < _values.Length; index++)
        {
            var value = _values[index];
            points[index] = new Point(inset + index * step, double.IsFinite(value) ? inset + height - (value - low) / (high - low) * height : double.NaN);
        }

        var dark = ChartPaint.IsDark(this);
        if (ShowArea)
        {
            context.DrawGeometry(DataColors.Fade(ColorIndex, dark), null, ChartPaint.Area(points, Bounds.Height));
        }

        context.DrawGeometry(null, new Pen(DataColors.Brush(ColorIndex, dark), Thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), ChartPaint.Line(points));
    }
}
