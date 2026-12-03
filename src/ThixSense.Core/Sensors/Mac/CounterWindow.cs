using System.Diagnostics;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>What a poll does with the counters it read (<see cref="MacSensorMath.ClassifyWindow"/>).</summary>
internal enum CounterWindowKind
{
    /// <summary>No baseline yet, or the Mac slept: the counters become the baseline, no rates this tick.</summary>
    Baseline,

    /// <summary>Too soon after the baseline: it stays, the rates of the last full window are repeated.</summary>
    TooShort,

    /// <summary>Rates over the window; the counters become the new baseline.</summary>
    Full,
}

/// <summary>
/// The baseline of a counter area (Mach CPU ticks, disk and network bytes) and the rates of its last full window. Rates are computed over at least
/// <see cref="MacSensorMath.MinimumWindowSeconds"/>: when the hardware changed, the hub discovers and polls again within a few milliseconds – over
/// such a window a CPU core gets 0–3 ticks of 10 ms (0 / 33 / 100 %), and a 2 MB write becomes 130 MB/s, straight into Minimum and Maximum. Such a
/// poll keeps the baseline and repeats the rates of the last full window (the values of the first poll of that tick, which the hub dropped with
/// the old catalog). A discovery keeps the baseline; a sleep starts a new one (an interval over a sleep is not divided by the awake seconds).
/// Pure: the counters and the Stopwatch timestamps come from the caller.
/// </summary>
internal sealed class CounterWindow<T>
    where T : class
{
    private readonly Dictionary<string, double> _rates = new(StringComparer.Ordinal);
    private T? _baseline;
    private long _baselineTimestamp;

    /// <summary>
    /// The window from the baseline to <paramref name="current"/> (read at <paramref name="timestamp"/>, a Stopwatch timestamp taken right
    /// after reading): the previous counters and the seconds between them – <paramref name="current"/> is the new baseline. Null when there is
    /// no baseline yet or the Mac slept (<paramref name="current"/> becomes the baseline, nothing to repeat), or when the window is too short
    /// (the baseline stays; <see cref="RepeatLast"/> gives the last rates).
    /// </summary>
    public (T Previous, double Seconds)? Advance(T current, long timestamp, bool afterSleep)
    {
        var seconds = _baseline is null ? 0 : Stopwatch.GetElapsedTime(_baselineTimestamp, timestamp).TotalSeconds;
        var kind = MacSensorMath.ClassifyWindow(_baseline is not null, seconds, afterSleep);
        if (kind == CounterWindowKind.TooShort)
        {
            return null;
        }

        var previous = _baseline;
        _baseline = current;
        _baselineTimestamp = timestamp;
        _rates.Clear();
        return kind == CounterWindowKind.Full && previous is not null ? (previous, seconds) : null;
    }

    /// <summary>Sets a rate of this window (and remembers it for a poll that comes too soon).</summary>
    public void Set(MacTick tick, string key, double? rate)
    {
        if (rate is { } value && double.IsFinite(value))
        {
            _rates[key] = value;
            tick.Set(key, value);
        }
    }

    /// <summary>The rates of the last full window again (none after a new baseline).</summary>
    public void RepeatLast(MacTick tick)
    {
        foreach (var (key, value) in _rates)
        {
            tick.Set(key, value);
        }
    }
}
