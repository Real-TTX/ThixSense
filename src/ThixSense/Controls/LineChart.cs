using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MatDesktop;

namespace ThixSense.Controls;

/// <summary>
/// One series of a <see cref="LineChart"/>: its name, its colour of the data palette, the times and the values (in the unit of the chart; NaN = no
/// value) and how a value is written in the tooltip ("54 °C").
/// </summary>
public sealed record ChartSeries(string Name, int ColorIndex, IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<double> Values, Func<double, string> Format);

/// <summary>
/// A line chart over time (the history of a sensor, the values of a log): a value axis with round steps and its unit, a time axis, hairlines of
/// the theme, one line per series in the colours of the data palette (a single series gets a soft area under it). The pointer shows the values at
/// its time; with <see cref="IsZoomable"/> a drag across the chart zooms into that range and a double click (or <see cref="ResetZoom"/>) shows all
/// again. Thousands of samples are thinned to the pixels (the lowest and highest of each column), so a long log draws as fast as a short one.
/// </summary>
public sealed class LineChart : Control
{
    private IReadOnlyList<ChartSeries> _series = [];
    private DateTimeOffset? _zoomStart;
    private DateTimeOffset? _zoomEnd;
    private Point? _hover;
    private double? _dragStart;
    private Rect _plot;
    private (DateTimeOffset Start, DateTimeOffset End) _shown;

    public LineChart()
    {
        ClipToBounds = true;
        Focusable = false;
        MinHeight = 120;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>The range shown changed (a zoom, or back to everything).</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>The unit written above the value axis ("°C", "W"); empty: none.</summary>
    public string Unit { get; set; } = "";

    /// <summary>A fixed bottom of the value axis (0 for a load, a level …), else the lowest value.</summary>
    public double? Floor { get; set; }

    /// <summary>A fixed top of the value axis (100 for a load), else the highest value.</summary>
    public double? Ceiling { get; set; }

    /// <summary>The time range when not zoomed (the history window: now − 10 min … now); null: the range of the values.</summary>
    public (DateTimeOffset Start, DateTimeOffset End)? Window { get; set; }

    /// <summary>A drag across the chart zooms into the range (the chart of a log).</summary>
    public bool IsZoomable { get; set; }

    /// <summary>The text while there are no values.</summary>
    public string EmptyText { get; set; } = T("Noch keine Werte", "No values yet");

    public IReadOnlyList<ChartSeries> Series
    {
        get => _series;
        set
        {
            _series = value;
            UpdateName();
            InvalidateVisual();
        }
    }

    /// <summary>Whether the chart shows a part of its range.</summary>
    public bool IsZoomed => _zoomStart is not null;

    /// <summary>The time range drawn now.</summary>
    public (DateTimeOffset Start, DateTimeOffset End) ShownRange => _shown;

    /// <summary>Shows only <paramref name="start"/> … <paramref name="end"/> (several charts of one log zoom together).</summary>
    public void ZoomTo(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            return;
        }

        (_zoomStart, _zoomEnd) = (start, end);
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResetZoom()
    {
        if (_zoomStart is null)
        {
            return;
        }

        (_zoomStart, _zoomEnd) = (null, null);
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The same range as another chart, without raising <see cref="ZoomChanged"/> (the charts of one log follow each other).</summary>
    public void FollowZoom(LineChart other)
    {
        (_zoomStart, _zoomEnd) = (other._zoomStart, other._zoomEnd);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var muted = ChartPaint.Brush(this, "Mat.TextMuted");
        var hairline = new Pen(ChartPaint.Brush(this, "Mat.Border"), 1);
        var (start, end) = Range();
        _shown = (start, end);
        var span = Math.Max(1, (end - start).TotalSeconds);

        var visible = _series.Select(series => VisibleIndices(series, start, end)).ToList();
        var values = _series.SelectMany((series, index) => Enumerable.Range(visible[index].From, Math.Max(0, visible[index].To - visible[index].From))
            .Select(i => series.Values[i])).Where(double.IsFinite).ToList();
        if (values.Count == 0)
        {
            var empty = ChartPaint.Text(this, EmptyText, MatTokens.Type.FsSm, muted);
            context.DrawText(empty, new Point((Bounds.Width - empty.Width) / 2, (Bounds.Height - empty.Height) / 2));
            return;
        }

        var low = Math.Min(Floor ?? values.Min(), values.Min());
        var high = Math.Max(Ceiling ?? values.Max(), values.Max());
        var (first, last, step) = ChartPaint.NiceRange(low, high);
        var labels = new List<(double Value, FormattedText Text)>();
        for (var tick = first; tick <= last + step / 2; tick += step)
        {
            labels.Add((tick, ChartPaint.Text(this, ChartPaint.AxisNumber(tick, step), MatTokens.Type.FsXs, muted)));
        }

        var left = labels.Max(label => label.Text.Width) + 10;
        var top = Unit.Length > 0 ? 24.0 : 8.0;
        _plot = new Rect(left, top, Math.Max(10, Bounds.Width - left - 10), Math.Max(10, Bounds.Height - top - 26));
        if (Unit.Length > 0)
        {
            var unit = ChartPaint.Text(this, Unit, MatTokens.Type.FsXs, muted, FontWeight.SemiBold);
            context.DrawText(unit, new Point(Math.Max(0, left - 10 - unit.Width), 2));
        }

        double Y(double value) => _plot.Bottom - (value - first) / (last - first) * _plot.Height;
        double X(DateTimeOffset time) => _plot.Left + (time - start).TotalSeconds / span * _plot.Width;

        foreach (var (value, text) in labels)
        {
            var y = Math.Round(Y(value)) + 0.5;
            context.DrawLine(hairline, new Point(_plot.Left, y), new Point(_plot.Right, y));
            context.DrawText(text, new Point(left - 10 - text.Width, y - text.Height / 2));
        }

        DrawTimeAxis(context, start, end, muted);

        var dark = ChartPaint.IsDark(this);
        for (var index = 0; index < _series.Count; index++)
        {
            var series = _series[index];
            var points = Points(series, visible[index], X, Y);
            if (points.Count == 0)
            {
                continue;
            }

            using (context.PushClip(_plot.Inflate(2)))
            {
                if (_series.Count == 1)
                {
                    context.DrawGeometry(DataColors.Fade(series.ColorIndex, dark), null, ChartPaint.Area(points, _plot.Bottom));
                }

                context.DrawGeometry(null, new Pen(DataColors.Brush(series.ColorIndex, dark), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round),
                    ChartPaint.Line(points));
            }
        }

        DrawSelection(context);
        DrawHover(context, start, span, X, Y, dark);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        if (e.ClickCount == 2)
        {
            ResetZoom();
            return;
        }

        if (IsZoomable && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && _plot.Contains(point))
        {
            _dragStart = point.X;
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _hover = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is not { } from)
        {
            return;
        }

        _dragStart = null;
        e.Pointer.Capture(null);
        var to = e.GetPosition(this).X;
        if (Math.Abs(to - from) >= 8)
        {
            var (start, end) = Range();
            DateTimeOffset At(double x) => start + TimeSpan.FromSeconds((Math.Clamp(x, _plot.Left, _plot.Right) - _plot.Left) / _plot.Width * (end - start).TotalSeconds);
            ZoomTo(At(Math.Min(from, to)), At(Math.Max(from, to)));
        }

        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    /// <summary>The range drawn: the zoom, else the window, else from the first to the last time of the values.</summary>
    private (DateTimeOffset Start, DateTimeOffset End) Range()
    {
        if (_zoomStart is { } zoomStart && _zoomEnd is { } zoomEnd)
        {
            return (zoomStart, zoomEnd);
        }

        if (Window is { } window)
        {
            return window;
        }

        var times = _series.Where(series => series.Times.Count > 0).ToList();
        if (times.Count == 0)
        {
            var now = ThixSense.Core.Infrastructure.AppClock.UtcNow;
            return (now.AddMinutes(-1), now);
        }

        var first = times.Min(series => series.Times[0]);
        var last = times.Max(series => series.Times[^1]);
        return last > first ? (first, last) : (first.AddSeconds(-30), first.AddSeconds(30));
    }

    /// <summary>The indices of a series inside the range (and one beyond at each side, so the line reaches the edge).</summary>
    private static (int From, int To) VisibleIndices(ChartSeries series, DateTimeOffset start, DateTimeOffset end)
    {
        var count = Math.Min(series.Times.Count, series.Values.Count);
        var from = LowerBound(series.Times, count, start);
        var to = LowerBound(series.Times, count, end);
        while (to < count && series.Times[to] <= end)
        {
            to++;
        }

        return (Math.Max(0, from - 1), Math.Min(count, to + 1));
    }

    private static int LowerBound(IReadOnlyList<DateTimeOffset> times, int count, DateTimeOffset value)
    {
        int low = 0, high = count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (times[middle] < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>The points of a series; more samples than pixels are thinned to the lowest and highest value of each pixel column.</summary>
    private List<Point> Points(ChartSeries series, (int From, int To) range, Func<DateTimeOffset, double> x, Func<double, double> y)
    {
        var points = new List<Point>();
        var count = range.To - range.From;
        if (count <= 0)
        {
            return points;
        }

        if (count <= _plot.Width * 2)
        {
            for (var index = range.From; index < range.To; index++)
            {
                var value = series.Values[index];
                points.Add(new Point(x(series.Times[index]), double.IsFinite(value) ? y(value) : double.NaN));
            }

            return points;
        }

        var column = int.MinValue;
        double low = double.NaN, high = double.NaN, columnX = 0;
        void Flush()
        {
            if (column == int.MinValue)
            {
                return;
            }

            points.Add(new Point(columnX, double.IsFinite(high) ? y(high) : double.NaN));
            if (double.IsFinite(low) && low != high)
            {
                points.Add(new Point(columnX + 0.5, y(low)));
            }
        }

        for (var index = range.From; index < range.To; index++)
        {
            var position = x(series.Times[index]);
            var pixel = (int)Math.Floor(position);
            if (pixel != column)
            {
                Flush();
                column = pixel;
                columnX = position;
                low = high = double.NaN;
            }

            var value = series.Values[index];
            if (double.IsFinite(value))
            {
                low = double.IsFinite(low) ? Math.Min(low, value) : value;
                high = double.IsFinite(high) ? Math.Max(high, value) : value;
            }
        }

        Flush();
        return points;
    }

    private void DrawTimeAxis(DrawingContext context, DateTimeOffset start, DateTimeOffset end, IBrush? muted)
    {
        var span = end - start;
        var step = ChartPaint.TimeStep(span, _plot.Width);
        var withSeconds = step < TimeSpan.FromMinutes(1);
        var local = start.ToLocalTime();
        var stepTicks = step.Ticks;
        var firstTicks = (local.DateTime.Ticks + stepTicks - 1) / stepTicks * stepTicks;
        for (var ticks = firstTicks; ticks <= local.DateTime.Ticks + span.Ticks; ticks += stepTicks)
        {
            var time = new DateTimeOffset(new DateTime(ticks), local.Offset);
            var x = _plot.Left + (time - start).TotalSeconds / Math.Max(1, span.TotalSeconds) * _plot.Width;
            var text = ChartPaint.Text(this, AxisTime(time, withSeconds, span > TimeSpan.FromDays(1)), MatTokens.Type.FsXs, muted);
            var left = Math.Clamp(x - text.Width / 2, _plot.Left - 4, Bounds.Width - text.Width);
            context.DrawText(text, new Point(left, _plot.Bottom + 7));
        }
    }

    /// <summary>A label of the time axis: "14:32:10", "30.11. 14:32", "14:32" (English in the culture: "2:32:10 PM", "Nov 30 2:32 PM", "2:32 PM").</summary>
    private static string AxisTime(DateTimeOffset time, bool withSeconds, bool withDay)
    {
        if (IsGerman)
        {
            return time.ToString(withSeconds ? "HH:mm:ss" : withDay ? "dd.MM. HH:mm" : "HH:mm");
        }

        return withSeconds ? time.ToString("T", Culture)
            : withDay ? time.ToString(Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal), Culture) + " " + time.ToString("t", Culture)
            : time.ToString("t", Culture);
    }

    private void DrawSelection(DrawingContext context)
    {
        if (_dragStart is not { } from || _hover is not { } hover)
        {
            return;
        }

        var to = Math.Clamp(hover.X, _plot.Left, _plot.Right);
        var rect = new Rect(new Point(Math.Min(from, to), _plot.Top), new Point(Math.Max(from, to), _plot.Bottom));
        context.DrawRectangle(ChartPaint.Brush(this, "Mat.AccentSoft"), new Pen(ChartPaint.Brush(this, "Mat.Accent"), 1), rect);
    }

    /// <summary>Under the pointer: a line at its time, the values of every series there and a box with them.</summary>
    private void DrawHover(DrawingContext context, DateTimeOffset start, double span, Func<DateTimeOffset, double> x, Func<double, double> y, bool dark)
    {
        if (_hover is not { } hover || _dragStart is not null || !_plot.Contains(hover) || _series.Count == 0)
        {
            return;
        }

        var time = start + TimeSpan.FromSeconds((hover.X - _plot.Left) / _plot.Width * span);
        var rows = new List<(ChartSeries Series, double Value, DateTimeOffset Time)>();
        foreach (var series in _series)
        {
            var count = Math.Min(series.Times.Count, series.Values.Count);
            if (count == 0)
            {
                continue;
            }

            var index = Math.Clamp(LowerBound(series.Times, count, time), 0, count - 1);
            if (index > 0 && (series.Times[index] - time).Duration() > (series.Times[index - 1] - time).Duration())
            {
                index--;
            }

            rows.Add((series, series.Values[index], series.Times[index]));
        }

        if (rows.Count == 0)
        {
            return;
        }

        var at = x(rows[0].Time);
        context.DrawLine(new Pen(ChartPaint.Brush(this, "Mat.BorderStrong"), 1), new Point(at, _plot.Top), new Point(at, _plot.Bottom));
        foreach (var row in rows.Where(row => double.IsFinite(row.Value)))
        {
            context.DrawEllipse(ChartPaint.Brush(this, "Mat.Surface"), new Pen(DataColors.Brush(row.Series.ColorIndex, dark), 2), new Point(x(row.Time), y(row.Value)), 4, 4);
        }

        var text = ChartPaint.Brush(this, "Mat.Text");
        var lines = new List<(FormattedText Text, int? Color)>
        {
            (ChartPaint.Text(this, rows[0].Time.ToLocalTime().ToString("HH:mm:ss"), MatTokens.Type.FsXs, ChartPaint.Brush(this, "Mat.TextMuted")), null),
        };
        lines.AddRange(rows.Select(row => (ChartPaint.Text(this, $"{row.Series.Name}  {row.Series.Format(row.Value)}", MatTokens.Type.FsSm, text), (int?)row.Series.ColorIndex)));
        var width = lines.Max(line => line.Text.Width + (line.Color is null ? 0 : 16)) + 20;
        var height = lines.Sum(line => line.Text.Height + 2) + 14;
        var boxX = hover.X + 14 + width > Bounds.Width ? hover.X - 14 - width : hover.X + 14;
        var box = new Rect(Math.Max(0, boxX), Math.Clamp(hover.Y - height / 2, 0, Math.Max(0, Bounds.Height - height)), width, height);
        context.DrawRectangle(ChartPaint.Brush(this, "Mat.Surface"), new Pen(ChartPaint.Brush(this, "Mat.BorderStrong"), 1), box, MatTokens.Size.Radius, MatTokens.Size.Radius);
        var lineY = box.Top + 7;
        foreach (var (line, color) in lines)
        {
            var textX = box.Left + 10;
            if (color is { } index)
            {
                context.DrawEllipse(DataColors.Brush(index, dark), null, new Point(textX + 4, lineY + line.Height / 2), 4, 4);
                textX += 16;
            }

            context.DrawText(line, new Point(textX, lineY));
            lineY += line.Height + 2;
        }
    }

    private void UpdateName() =>
        AutomationProperties.SetName(this, _series.Count == 0 ? EmptyText : T("Diagramm: ", "Chart: ") + string.Join(", ", _series.Select(series => series.Name)));
}
