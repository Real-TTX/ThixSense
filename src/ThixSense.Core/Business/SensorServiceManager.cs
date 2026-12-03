using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>Where the sensor service stands.</summary>
public enum SensorServiceState
{
    /// <summary>Not on this system (macOS needs none).</summary>
    NotSupported,
    NotInstalled,
    Stopped,
    Running,

    /// <summary>Installed, but with another protocol version than this ThixSense: "Sensordienst aktualisieren".</summary>
    Outdated,
}

/// <summary>The state of the sensor service and of the PawnIO driver, in words for the settings tab "Sensoren".</summary>
public sealed record SensorServiceStatus(SensorServiceState Service, bool IsDriverInstalled, string? Version, string Message);

/// <summary>
/// Windows: the sensor service (LocalSystem, "ThixSense.exe --sensor-service", in %ProgramFiles%\ThixSense\Sensordienst – writable for
/// administrators only, never a folder the user can write) that reads what needs rights (CPU temperatures, voltages, SuperIO fans, SMART) through
/// the PawnIO driver and answers over the pipe <see cref="PipeName"/>. Its state, and install / update / remove through
/// <see cref="ElevationService"/> (policy DisableSensorService). Still in work: today the state is "nicht eingerichtet" and the actions say so.
/// </summary>
public static class SensorServiceManager
{
    public const string ServiceName = "ThixSense.Sensors";

    /// <summary>The pipe of the service; every message carries <see cref="ProtocolVersion"/>.</summary>
    public const string PipeName = "ThixSense.Sensors";

    public const int ProtocolVersion = 1;

    /// <summary>The argument the service is started with.</summary>
    public const string ServiceArgument = "--sensor-service";

    private const string InWork = "Der Sensordienst ist noch in Arbeit – bis dahin liest ThixSense, was ohne Administratorrechte geht.";

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>The folder the service runs from (%ProgramFiles%\ThixSense\Sensordienst).</summary>
    public static string ServiceFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ThixSense", "Sensordienst");

    /// <summary>The state of service and driver (never throws; asks nothing that needs rights).</summary>
    public static SensorServiceStatus GetStatus() => IsSupported
        ? new SensorServiceStatus(SensorServiceState.NotInstalled, false, null, InWork)
        : new SensorServiceStatus(SensorServiceState.NotSupported, false, null, "Auf diesem System braucht ThixSense keinen Sensordienst.");

    /// <summary>Installs the service and the driver (asks for administrator rights).</summary>
    public static Task<ElevatedResult> InstallAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(new ElevatedJob(ElevatedJobKind.InstallSensorService, executablePath), executablePath, cancellationToken);

    /// <summary>Replaces the service with the one of this version (after an update of ThixSense).</summary>
    public static Task<ElevatedResult> UpdateAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(new ElevatedJob(ElevatedJobKind.UpdateSensorService, executablePath), executablePath, cancellationToken);

    /// <summary>Removes the service and its folder (the driver stays unless <see cref="RemoveDriverAsync"/>).</summary>
    public static Task<ElevatedResult> RemoveAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(new ElevatedJob(ElevatedJobKind.RemoveSensorService), executablePath, cancellationToken);

    /// <summary>Removes the PawnIO driver.</summary>
    public static Task<ElevatedResult> RemoveDriverAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(new ElevatedJob(ElevatedJobKind.RemovePawnIo), executablePath, cancellationToken);

    /// <summary>The elevated side of a job (called by <see cref="ElevationService.RunHost"/> with administrator rights).</summary>
    internal static ElevatedResult RunElevated(ElevatedJob job) => new(false, InWork);

    private static Task<ElevatedResult> RunAsync(ElevatedJob job, string executablePath, CancellationToken cancellationToken)
    {
        AccessPolicy.EnsureSensorServiceAllowed();
        if (!IsSupported)
        {
            throw new BusinessException("Auf diesem System braucht ThixSense keinen Sensordienst.");
        }

        throw new BusinessException(InWork);
    }
}
