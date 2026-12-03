namespace ThixSense.Core.Sensors;

/// <summary>Picks the source of this computer: the demo when asked ("--demo" or THIXSENSE_DEMO=1), else the platform source.</summary>
public static class SensorSources
{
    /// <summary>The argument that starts ThixSense with the demo computer.</summary>
    public const string DemoArgument = "--demo";

    /// <summary>The environment variable that does the same (1 / true).</summary>
    public const string DemoVariable = "THIXSENSE_DEMO";

    /// <summary>Whether the demo is asked for by the arguments or the environment.</summary>
    public static bool IsDemoRequested(IEnumerable<string> args)
    {
        if (args.Contains(DemoArgument))
        {
            return true;
        }

        var variable = Environment.GetEnvironmentVariable(DemoVariable);
        return variable is "1" || string.Equals(variable, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The source to start the hub with. <paramref name="demo"/>: the desktop of <see cref="DemoSensorSource"/>. Otherwise the platform source –
    /// not there yet (Windows: LibreHardwareMonitor + the sensor service, macOS: IOKit/IOReport come next): <see cref="NullSensorSource"/>.
    /// </summary>
    public static ISensorSource Create(bool demo) => demo ? new DemoSensorSource() : new NullSensorSource();
}
