using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The warnings of something that fails again and again – a device whose update throws at every poll, a drive that went away: per key the first
/// failure, then every <see cref="Every"/>th (with the count), and once when it works again. A device that fails every second writes about 1 440
/// lines a day instead of 86 400. Used from one thread (its owner's).
/// </summary>
internal sealed class RepeatedFailures(Action<string>? warn = null, Action<string>? info = null)
{
    /// <summary>After the first failure, every how many failures one is logged.</summary>
    public const int Every = 60;

    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);
    private readonly Action<string> _warn = warn ?? Log.Warning;
    private readonly Action<string> _info = info ?? Log.Info;

    /// <summary>One more failure of <paramref name="key"/>; returns whether it was logged.</summary>
    public bool Failed(string key, string message)
    {
        var count = _failures.GetValueOrDefault(key) + 1;
        _failures[key] = count;
        if (count != 1 && count % Every != 0)
        {
            return false;
        }

        _warn(count == 1 ? $"{key}: {message}" : $"{key}: {message} ({count} times in a row)");
        return true;
    }

    /// <summary><paramref name="key"/> worked; returns whether that ended a series of failures (then it is logged).</summary>
    public bool Succeeded(string key)
    {
        if (!_failures.Remove(key, out var count))
        {
            return false;
        }

        _info($"{key}: works again after {count} failure{(count == 1 ? "" : "s")}");
        return true;
    }
}
