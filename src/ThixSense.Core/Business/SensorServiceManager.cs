using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows;
using ThixSense.Core.Sensors.Windows.Native;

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

/// <summary>
/// The state of the sensor service and of the PawnIO driver, in words for the settings tab "Sensoren". <see cref="Version"/>: the service's
/// version (from its answer, else from its program file).
/// </summary>
public sealed record SensorServiceStatus(SensorServiceState Service, bool IsDriverInstalled, string? Version, string Message)
{
    /// <summary>The installed PawnIO version ("2.2.0"; null when none).</summary>
    public string? DriverVersion { get; init; }

    /// <summary>The service has the driver open (it reads CPU temperatures, voltages, mainboard fans).</summary>
    public bool IsDriverLoaded { get; init; }

    /// <summary>ThixSense installed PawnIO itself – only then it offers to remove it (another program may use it).</summary>
    public bool IsDriverRemovable { get; init; }

    /// <summary>The installed service is another version than this program ("Sensordienst aktualisieren" is offered, not urgent).</summary>
    public bool IsUpdateAvailable { get; init; }
}

/// <summary>
/// Windows: the sensor service (LocalSystem, "ThixSense.exe --sensor-service", in %ProgramFiles%\ThixSense\Sensordienst – writable for
/// administrators only, never a folder the user can write) that reads what needs rights (CPU temperatures, voltages, SuperIO fans, SMART) through
/// the PawnIO driver and answers over the pipe <see cref="PipeName"/>. Its state (<see cref="GetStatus"/>, never throws, asks nothing that needs
/// rights), and install / update / remove of service and driver through <see cref="ElevationService"/> (UAC; policy DisableSensorService checked
/// here and again on the elevated side). The elevated side (<see cref="RunElevated"/>) copies its OWN program file, runs sc.exe through
/// <see cref="ProcessRunner"/>, downloads the pinned PawnIO release and checks size and SHA-256 before it runs it.
/// </summary>
public static class SensorServiceManager
{
    public const string ServiceName = "ThixSense.Sensors";

    /// <summary>The pipe of the service; every message carries <see cref="ProtocolVersion"/>.</summary>
    public const string PipeName = "ThixSense.Sensors";

    public const int ProtocolVersion = 1;

    /// <summary>The argument the service is started with.</summary>
    public const string ServiceArgument = "--sensor-service";

    /// <summary>The service's name in Windows' list of services.</summary>
    public const string DisplayName = "ThixSense Sensordienst";

    public const string Description = "Liest Temperaturen, Spannungen, Lüfter und SMART für ThixSense (nur lesend).";

    private const string NotSupportedMessage = "Auf diesem System braucht ThixSense keinen Sensordienst.";

    /// <summary>How long a status query waits for the running service's answer.</summary>
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    [SupportedOSPlatformGuard("windows")]
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>The folder the service runs from (%ProgramFiles%\ThixSense\Sensordienst).</summary>
    public static string ServiceFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ThixSense", "Sensordienst");

    /// <summary>The service's program file (a copy of ThixSense.exe).</summary>
    public static string ServiceExecutable => Path.Combine(ServiceFolder, "ThixSense.exe");

    /// <summary>Tests: what the system would say about service and driver instead of asking it.</summary>
    internal static Func<SensorServiceFacts>? FactsForTests { get; set; }

    /// <summary>Tests: the machine the elevated side works on (files, registry, service state, download) – a recording fake.</summary>
    internal static ISensorServiceMachine? MachineForTests { get; set; }

    /// <summary>Tests: another PawnIO release than the pinned one (a local fake setup with its own hash).</summary>
    internal static PawnIoRelease? PawnIoReleaseForTests { get; set; }

    /// <summary>The state of service and driver (never throws; asks nothing that needs rights; up to 0.3 s when the service runs – not on the UI thread).</summary>
    public static SensorServiceStatus GetStatus()
    {
        if (!IsSupported)
        {
            return new SensorServiceStatus(SensorServiceState.NotSupported, false, null, NotSupportedMessage);
        }

        try
        {
            return Describe(FactsForTests?.Invoke() ?? ReadFacts());
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"The state of the sensor service could not be read: {exception.Message}");
            return new SensorServiceStatus(SensorServiceState.NotInstalled, false, null, $"Der Zustand des Sensordienstes ist unbekannt: {exception.Message}");
        }
    }

    /// <summary>Installs the service and – when missing – the PawnIO driver (one UAC prompt).</summary>
    public static Task<ElevatedResult> InstallAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(ElevatedJobKind.InstallSensorService, executablePath, cancellationToken);

    /// <summary>Replaces the service with the one of this version (after an update of ThixSense, or "veraltet").</summary>
    public static Task<ElevatedResult> UpdateAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(ElevatedJobKind.UpdateSensorService, executablePath, cancellationToken);

    /// <summary>Removes the service and its folder (the driver stays unless <see cref="RemoveDriverAsync"/>).</summary>
    public static Task<ElevatedResult> RemoveAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(ElevatedJobKind.RemoveSensorService, executablePath, cancellationToken);

    /// <summary>Installs the PawnIO driver alone (the service is there, the driver is missing) and restarts the service.</summary>
    public static Task<ElevatedResult> InstallDriverAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(ElevatedJobKind.InstallPawnIo, executablePath, cancellationToken);

    /// <summary>Removes the PawnIO driver – only one ThixSense installed (another program may use it).</summary>
    public static Task<ElevatedResult> RemoveDriverAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunAsync(ElevatedJobKind.RemovePawnIo, executablePath, cancellationToken);

    // ---- The elevated side ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The elevated side of a job (called by <see cref="ElevationService.RunHost"/> with administrator rights, after the job was checked).
    /// Nothing of the job but its kind is used: the program copied is this process's own, the folder, the commands and the PawnIO release are
    /// ThixSense's constants.
    /// </summary>
    internal static ElevatedResult RunElevated(ElevatedJob job)
    {
        if (!IsSupported)
        {
            return new ElevatedResult(false, NotSupportedMessage);
        }

        var machine = MachineForTests ?? CreateMachine();
        try
        {
            return job.Kind switch
            {
                ElevatedJobKind.InstallSensorService => Install(machine),
                ElevatedJobKind.UpdateSensorService => Update(machine),
                ElevatedJobKind.RemoveSensorService => Remove(machine),
                ElevatedJobKind.InstallPawnIo => InstallDriver(machine),
                ElevatedJobKind.RemovePawnIo => RemoveDriver(machine),
                _ => new ElevatedResult(false, "Diesen Auftrag gibt es nicht."),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                              or HttpRequestException or BusinessException)
        {
            Log.Error($"The sensor service job {job.Kind} failed", exception);
            return new ElevatedResult(false, exception.Message);
        }
    }

    /// <summary>The sc.exe arguments that create the service (ArgumentList elements: sc wants "option=" and the value as two arguments).</summary>
    internal static IReadOnlyList<string> CreateArguments(string executable) => ["create", .. ServiceOptions(executable)];

    /// <summary>The same options for a service that exists already (sc.exe answered 1073 to create).</summary>
    internal static IReadOnlyList<string> ConfigArguments(string executable) => ["config", .. ServiceOptions(executable)];

    /// <summary>Description, restart after a failure (5 s, 30 s, 2 min; also after an error exit), an unrestricted service SID.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>> SettingArguments() =>
    [
        ["description", ServiceName, Description],
        ["failure", ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/30000/restart/120000"],
        ["failureflag", ServiceName, "1"],
        ["sidtype", ServiceName, "unrestricted"],
    ];

    /// <summary>The service's environment: the single file's native libraries are extracted into the admin-only folder, never C:\Windows\Temp.</summary>
    internal static IReadOnlyList<string> ServiceEnvironment() => [$"DOTNET_BUNDLE_EXTRACT_BASE_DIR={Path.Combine(ServiceFolder, ".net")}"];

    /// <summary>sc.exe of this Windows (the full path – an elevated process never looks programs up in PATH).</summary>
    internal static string ScProgram => Path.Combine(Environment.SystemDirectory, "sc.exe");

    /// <summary>The words for the settings tab from what the system said (pure: tested with every state).</summary>
    internal static SensorServiceStatus Describe(SensorServiceFacts facts)
    {
        var driverVersion = facts.PawnIoVersion?.ToString(3);
        var installed = facts.PawnIoVersion is not null;
        var version = facts.Hello?.Version is { Length: > 0 } running ? running : facts.InstalledVersion;
        var status = facts.State switch
        {
            ServiceRunState.NotInstalled => new SensorServiceStatus(SensorServiceState.NotInstalled, installed, null,
                "Der Sensordienst ist nicht eingerichtet. Ohne ihn fehlen CPU-Temperaturen, Spannungen und Mainboard-Lüfter."),
            ServiceRunState.Stopped or ServiceRunState.Stopping => new SensorServiceStatus(SensorServiceState.Stopped, installed, version,
                "Der Sensordienst ist eingerichtet, läuft aber nicht."),
            ServiceRunState.Starting => new SensorServiceStatus(SensorServiceState.Running, installed, version, "Der Sensordienst startet …"),
            ServiceRunState.Running => DescribeRunning(facts, installed, version),
            _ => new SensorServiceStatus(SensorServiceState.NotInstalled, installed, null, "Der Zustand des Sensordienstes ist unbekannt."),
        };
        return status with
        {
            DriverVersion = driverVersion,
            IsDriverLoaded = facts.Hello?.PawnIoLoaded == true,
            IsDriverRemovable = installed && facts.PawnIoOurs,
            IsUpdateAvailable = status.Service is SensorServiceState.Running or SensorServiceState.Stopped or SensorServiceState.Outdated
                                && version is not null && version != AppInfo.Version,
        };
    }

    private static SensorServiceStatus DescribeRunning(SensorServiceFacts facts, bool driverInstalled, string? version)
    {
        if (facts.Answer == ServiceAvailability.Outdated)
        {
            return new SensorServiceStatus(SensorServiceState.Outdated, driverInstalled, version,
                "Der Sensordienst ist veraltet und wird nicht genutzt – bitte aktualisieren.");
        }

        if (facts.Answer != ServiceAvailability.Connected || facts.Hello is not { } hello)
        {
            return new SensorServiceStatus(SensorServiceState.Running, driverInstalled, version, "Der Sensordienst läuft, antwortet aber (noch) nicht.");
        }

        return new SensorServiceStatus(SensorServiceState.Running, driverInstalled, version, hello.PawnIoLoaded
            ? $"Der Sensordienst läuft (Version {hello.Version}) und liest alle Sensoren."
            : driverInstalled
                ? $"Der Sensordienst läuft (Version {hello.Version}), PawnIO ist aber nicht geladen – ein Neustart von Windows hilft meist."
                : $"Der Sensordienst läuft (Version {hello.Version}), aber PawnIO fehlt – keine CPU-Temperaturen, Spannungen und Mainboard-Lüfter.");
    }

    private static Task<ElevatedResult> RunAsync(ElevatedJobKind kind, string executablePath, CancellationToken cancellationToken)
    {
        AccessPolicy.EnsureSensorServiceAllowed();
        if (!IsSupported)
        {
            throw new BusinessException(NotSupportedMessage);
        }

        return RunAndRecheckAsync(kind, executablePath, cancellationToken);
    }

    private static async Task<ElevatedResult> RunAndRecheckAsync(ElevatedJobKind kind, string executablePath, CancellationToken cancellationToken)
    {
        var result = await ElevationService.RunAsync(new ElevatedJob(kind), executablePath, cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsWindows())
        {
            // the running source looks for the (new) service at its next poll, not only in 30 s
            WindowsSensors.CheckServiceSoon();
        }

        return result;
    }

    private static IReadOnlyList<string> ServiceOptions(string executable) =>
    [
        ServiceName, "binPath=", $"\"{executable}\" {ServiceArgument}", "start=", "delayed-auto", "obj=", "LocalSystem", "DisplayName=", DisplayName,
    ];

    private static ElevatedResult Install(ISensorServiceMachine machine)
    {
        var driver = EnsurePawnIo(machine);
        machine.CreateFolder(ServiceFolder);
        if (!machine.IsAdminOnly(ServiceFolder))
        {
            return new ElevatedResult(false, $"Der Ordner {ServiceFolder} ist nicht nur für Administratoren beschreibbar – der Sensordienst wird dort nicht eingerichtet.");
        }

        var existed = machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled;
        if (existed)
        {
            StopService(machine);
        }

        if (CopyProgram(machine, restartOldService: existed) is { } failed)
        {
            return failed;
        }

        var created = Sc(CreateArguments(ServiceExecutable));
        if (created.ExitCode == 1073)
        {
            // it exists already: the same options again
            created = Sc(ConfigArguments(ServiceExecutable));
        }

        EnsureSucceeded(created, "einrichten");
        foreach (var arguments in SettingArguments())
        {
            EnsureSucceeded(Sc(arguments), "einstellen");
        }

        machine.SetServiceEnvironment(ServiceName, ServiceEnvironment());
        StartService();
        return new ElevatedResult(true, Join("Der Sensordienst ist eingerichtet und läuft.", driver.Message));
    }

    private static ElevatedResult Update(ISensorServiceMachine machine)
    {
        if (machine.QueryService(ServiceName).State == ServiceRunState.NotInstalled)
        {
            return Install(machine);
        }

        StopService(machine);
        if (CopyProgram(machine, restartOldService: true) is { } failed)
        {
            return failed;
        }

        EnsureSucceeded(Sc(ConfigArguments(ServiceExecutable)), "einstellen");
        machine.SetServiceEnvironment(ServiceName, ServiceEnvironment());
        StartService();
        return new ElevatedResult(true, "Der Sensordienst ist aktualisiert und läuft.");
    }

    private static ElevatedResult Remove(ISensorServiceMachine machine)
    {
        if (machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled)
        {
            StopService(machine);
            var deleted = Sc(["delete", ServiceName]);
            if (deleted.ExitCode is not (0 or 1060 or 1072))
            {
                EnsureSucceeded(deleted, "entfernen");
            }
        }

        machine.DeleteFolder(ServiceFolder);
        var driverNote = machine.PawnIoVersion() is not null && machine.IsPawnIoOurs ? "PawnIO bleibt eingerichtet (Einstellungen › Sensoren: entfernen)." : null;
        return new ElevatedResult(true, Join("Der Sensordienst ist entfernt.", driverNote));
    }

    private static ElevatedResult InstallDriver(ISensorServiceMachine machine)
    {
        var driver = EnsurePawnIo(machine);
        if (driver.Success && machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled)
        {
            // the service opens LibreHardwareMonitor anew – now with the driver
            StopService(machine);
            StartService();
        }

        return new ElevatedResult(driver.Success, driver.Message ?? "PawnIO ist eingerichtet.");
    }

    private static ElevatedResult RemoveDriver(ISensorServiceMachine machine)
    {
        if (machine.PawnIoVersion() is null)
        {
            machine.IsPawnIoOurs = false;
            return new ElevatedResult(true, "PawnIO ist nicht eingerichtet.");
        }

        if (!machine.IsPawnIoOurs)
        {
            return new ElevatedResult(false,
                "PawnIO wurde nicht von ThixSense eingerichtet – andere Programme (FanControl, LibreHardwareMonitor) nutzen es vielleicht. Entfernen über „Installierte Apps“ von Windows.");
        }

        if (UninstallerOf(machine.PawnIoUninstallString()) is not { } uninstaller)
        {
            return new ElevatedResult(false, "Das Deinstallationsprogramm von PawnIO wurde nicht gefunden.");
        }

        var serviceInstalled = machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled;
        if (serviceInstalled)
        {
            // the service holds the driver open
            StopService(machine);
        }

        var result = ProcessRunner.Run(uninstaller, ["-uninstall", "-silent"], TimeSpan.FromMinutes(5));
        if (serviceInstalled)
        {
            StartService();
        }

        if (result.ExitCode is not (0 or 3010))
        {
            return new ElevatedResult(false, $"Die Deinstallation von PawnIO endete mit Code {result.ExitCode}.");
        }

        machine.IsPawnIoOurs = false;
        return new ElevatedResult(true, result.ExitCode == 3010 ? "PawnIO ist entfernt – ein Neustart ist nötig." : "PawnIO ist entfernt.");
    }

    /// <summary>
    /// PawnIO when it is missing: the pinned release downloaded into the admin-only service folder, size and SHA-256 checked on the open file
    /// (kept open until the setup ran), "-install -silent" (0 or 3010 = reboot needed), ThixSense's marker set. A PawnIO ≥ 2.0 of another program
    /// is left alone; an older one is reported ("veraltet"), never upgraded.
    /// </summary>
    private static (bool Success, string? Message) EnsurePawnIo(ISensorServiceMachine machine)
    {
        var release = PawnIoReleaseForTests ?? PawnIoRelease.Pinned;
        if (machine.PawnIoVersion() is { } installed)
        {
            return installed >= PawnIoRelease.Minimum
                ? (true, null)
                : (false, $"PawnIO {installed.ToString(3)} ist veraltet – bitte von https://pawnio.eu aktualisieren.");
        }

        machine.CreateFolder(ServiceFolder);
        var setup = Path.Combine(ServiceFolder, "PawnIO_setup.exe");
        try
        {
            try
            {
                machine.Download(release.Url, setup);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException)
            {
                return (false, $"PawnIO konnte nicht geladen werden ({exception.Message}) – es lässt sich auch von https://pawnio.eu einrichten.");
            }

            ProcessResult result;
            using (var file = machine.OpenRead(setup))
            {
                if (!release.Matches(file))
                {
                    return (false, "Die geladene PawnIO-Datei stimmt nicht (Größe oder Prüfsumme) – nichts ausgeführt.");
                }

                // the file stays open (nobody can swap it) until the setup has started and ended
                result = ProcessRunner.Run(setup, ["-install", "-silent"], TimeSpan.FromMinutes(5));
            }

            if (result.ExitCode is not (0 or 3010))
            {
                return (false, $"Das PawnIO-Setup endete mit Code {result.ExitCode}.");
            }

            machine.IsPawnIoOurs = true;
            return (true, result.ExitCode == 3010 ? "PawnIO ist eingerichtet – ein Neustart ist nötig." : "PawnIO ist eingerichtet.");
        }
        finally
        {
            try
            {
                machine.DeleteFile(setup);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"The PawnIO setup could not be deleted: {exception.Message}");
            }
        }
    }

    /// <summary>The program of PawnIO's UninstallString ("\"C:\Program Files\PawnIO\uninstall.exe\" -uninstall" → the path).</summary>
    internal static string? UninstallerOf(string? uninstallString)
    {
        if (string.IsNullOrWhiteSpace(uninstallString))
        {
            return null;
        }

        var text = uninstallString.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? text[..(exe + 4)] : null;
    }

    /// <summary>
    /// Copies this program over the service's. When that fails (an antivirus holds the file …) the old service is started again – it keeps working –
    /// and the job ends with the reason.
    /// </summary>
    private static ElevatedResult? CopyProgram(ISensorServiceMachine machine, bool restartOldService)
    {
        try
        {
            machine.CopyOwnProgram(ServiceExecutable);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("The sensor service's program could not be replaced", exception);
            if (restartOldService)
            {
                StartService();
            }

            return new ElevatedResult(false, restartOldService
                ? $"Der Sensordienst ließ sich nicht ersetzen ({exception.Message}) – der bisherige läuft weiter."
                : $"Der Sensordienst ließ sich nicht kopieren ({exception.Message}).");
        }
    }

    private static void StopService(ISensorServiceMachine machine)
    {
        var stopped = Sc(["stop", ServiceName]);
        if (stopped.ExitCode is not (0 or 1062 or 1060))
        {
            Log.Warning($"sc stop answered {stopped.ExitCode}: {stopped.Message}");
        }

        if (!machine.WaitForServiceStopped(ServiceName, StopTimeout))
        {
            throw new BusinessException("Der Sensordienst hält nicht an – bitte später noch einmal versuchen.");
        }
    }

    private static void StartService()
    {
        var started = Sc(["start", ServiceName]);
        if (started.ExitCode is not (0 or 1056))
        {
            EnsureSucceeded(started, "starten");
        }
    }

    private static ProcessResult Sc(IReadOnlyList<string> arguments)
    {
        var result = ProcessRunner.Run(ScProgram, arguments, TimeSpan.FromSeconds(60));
        Log.Info($"sc {string.Join(' ', arguments.Take(2))}: {result.ExitCode}");
        return result;
    }

    private static void EnsureSucceeded(ProcessResult result, string what)
    {
        if (result.ExitCode != 0)
        {
            throw new BusinessException($"Der Sensordienst ließ sich nicht {what} (sc.exe: {result.ExitCode} {result.Message}).");
        }
    }

    private static string Join(string message, string? addition) => addition is null ? message : $"{message} {addition}";

    [SupportedOSPlatform("windows")]
    private static ISensorServiceMachine CreateMachine() => new WindowsServiceMachine();

    [SupportedOSPlatform("windows")]
    private static SensorServiceFacts ReadFacts()
    {
        var query = ServiceControl.Query(ServiceName);
        ServiceAvailability? answer = null;
        ServiceHello? hello = null;
        if (query.State == ServiceRunState.Running)
        {
            var connection = ServiceSensorSource.Connect(timeout: StatusTimeout);
            answer = connection.Availability;
            hello = connection.Source?.Hello;
            connection.Source?.Dispose();
        }

        string? installedVersion = null;
        if (query.State != ServiceRunState.NotInstalled && File.Exists(ServiceExecutable))
        {
            installedVersion = FileVersionInfo.GetVersionInfo(ServiceExecutable).ProductVersion;
        }

        return new SensorServiceFacts(query.State, answer, hello, installedVersion, PawnIoState.InstalledVersion(), PawnIoState.IsInstalledByThixSense());
    }
}

/// <summary>What the system says about the service and the driver (the input of <see cref="SensorServiceManager.Describe"/>).</summary>
internal sealed record SensorServiceFacts(ServiceRunState State, ServiceAvailability? Answer, ServiceHello? Hello, string? InstalledVersion,
    Version? PawnIoVersion, bool PawnIoOurs);
