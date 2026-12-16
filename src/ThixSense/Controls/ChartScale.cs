using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense.Controls;

/// <summary>
/// How the values of a kind are drawn on a chart: the unit of its axis (°C or °F by the setting; B/s … GB/s, GB or TB by the largest value), the
/// conversion of a base value into it, the words of a value in the tooltip and the fixed ends of the axis (0 … 100 % for a load, 0 for power, fans
/// and data). Values stay in the base unit everywhere else (SensorFormat).
/// </summary>
internal sealed record ChartScale(SensorKind Kind, string Unit, double Divisor)
{
    private static readonly string[] Rates = ["B/s", "KB/s", "MB/s", "GB/s"];

    /// <summary>The scale of a kind for values up to <paramref name="largest"/> (base unit).</summary>
    public static ChartScale For(SensorKind kind, double largest)
    {
        largest = double.IsFinite(largest) ? Math.Abs(largest) : 0;
        switch (kind)
        {
            case SensorKind.Throughput:
                var unit = 0;
                while (largest >= 1024 && unit < Rates.Length - 1)
                {
                    largest /= 1024;
                    unit++;
                }

                return new ChartScale(kind, Rates[unit], Math.Pow(1024, unit));
            case SensorKind.Data when largest >= 1024:
                return new ChartScale(kind, "TB", 1024);
            case SensorKind.SmallData when largest >= 10_240:
                return new ChartScale(kind, "GB", 1024);
            default:
                return new ChartScale(kind, SensorFormat.Unit(kind), 1);
        }
    }

    /// <summary>A base value as it is drawn.</summary>
    public double ToChart(double value) => double.IsFinite(value) ? SensorFormat.FromBase(Kind, value) / Divisor : double.NaN;

    /// <summary>A drawn value in words ("54 °C", "12,4 MB/s").</summary>
    public string Format(double value) => double.IsFinite(value)
        ? value.ToString(Decimals(Math.Abs(value)), SensorFormat.Culture) + " " + Unit
        : "–";

    /// <summary>The fixed bottom of the axis (null: the lowest value).</summary>
    public double? Floor => Kind is SensorKind.Load or SensorKind.Control or SensorKind.Level or SensorKind.Humidity or SensorKind.Power or SensorKind.Fan
        or SensorKind.Throughput or SensorKind.Data or SensorKind.SmallData or SensorKind.Current or SensorKind.Flow ? 0 : null;

    /// <summary>The fixed top of the axis (100 for percent).</summary>
    public double? Ceiling => Texts.IsPercent(Kind) ? 100 : null;

    private string Decimals(double value) => Kind switch
    {
        SensorKind.Temperature or SensorKind.Clock or SensorKind.Fan or SensorKind.Humidity => "#,##0",
        SensorKind.Load or SensorKind.Control or SensorKind.Level => value < 10 ? "0.0" : "0",
        SensorKind.Voltage => "0.000",
        SensorKind.Current => "0.00",
        SensorKind.Throughput when Divisor == 1 => "#,##0",
        _ => value >= 100 ? "#,##0" : "0.0",
    };
}
