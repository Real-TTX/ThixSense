namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// When to try LibreHardwareMonitor again after it did not open (in the app and in the sensor service): after 1, 2, 4, 8 and then every 15
/// minutes. Not every minute: LHM cannot close what a failed open left behind, so every attempt costs a little that is never given back.
/// </summary>
internal static class RetrySchedule
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(15);

    /// <summary>The wait after the <paramref name="attempt"/>th failed attempt (1-based).</summary>
    public static TimeSpan DelayAfter(int attempt) =>
        TimeSpan.FromMinutes(Math.Min(Longest.TotalMinutes, Math.Pow(2, Math.Clamp(attempt - 1, 0, 10))));
}
