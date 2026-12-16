using System.Diagnostics;
using System.Globalization;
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

    /// <summary>Installed, but with an older protocol version than this ThixSense: "Sensordienst aktualisieren".</summary>
    Outdated,

    /// <summary>Installed, but with a newer protocol version than this ThixSense (another account updated it): "ThixSense aktualisieren".</summary>
    Newer,
}

/// <summary>
/// The state of the sensor service and of the PawnIO driver, in words for the settings tab "Sensoren". <see cref="Version"/>: the service's
/// version (from its answer, else from its program file). The Can… properties say which actions the tab offers.
/// </summary>
public sealed record SensorServiceStatus(SensorServiceState Service, bool IsDriverInstalled, string? Version, string Message)
{
    /// <summary>The installed PawnIO version ("2.2.0"; null when none).</summary>
    public string? DriverVersion { get; init; }

    /// <summary>The service has the driver open (it reads CPU temperatures, voltages, mainboard fans).</summary>
    public bool IsDriverLoaded { get; init; }

    /// <summary>ThixSense installed PawnIO itself – only then it offers to remove it (another program may use it).</summary>
    public bool IsDriverRemovable { get; init; }

    /// <summary>The installed service is an older version than this program ("Sensordienst aktualisieren" is offered, not urgent).</summary>
    public bool IsUpdateAvailable { get; init; }

    /// <summary>The service is installed (running, stopped, outdated or newer).</summary>
    public bool IsInstalled => Service is SensorServiceState.Running or SensorServiceState.Stopped or SensorServiceState.Outdated or SensorServiceState.Newer;

    /// <summary>"Einrichten": the service is not installed.</summary>
    public bool CanInstall => Service == SensorServiceState.NotInstalled;

    /// <summary>"Aktualisieren": an older protocol or version, or stopped (the job starts it again) – never a newer service.</summary>
    public bool CanUpdate => Service is SensorServiceState.Outdated or SensorServiceState.Stopped || (IsUpdateAvailable && Service == SensorServiceState.Running);

    /// <summary>"Entfernen": the service is installed.</summary>
    public bool CanRemove => IsInstalled;

    /// <summary>"PawnIO einrichten": the service is installed and the driver is missing.</summary>
    public bool CanInstallDriver => IsInstalled && !IsDriverInstalled;

    /// <summary>"PawnIO entfernen": no service, and ThixSense installed PawnIO (another program's PawnIO is never offered).</summary>
    public bool CanRemoveDriver => !IsInstalled && IsDriverRemovable;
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

    private static string NotSupportedMessage => T("Auf diesem System braucht ThixSense keinen Sensordienst.", "ThixSense needs no sensor service on this system.");

    /// <summary>How long a status query waits for the running service's answer.</summary>
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ScTimeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(5);

    [SupportedOSPlatformGuard("windows")]
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>The folder the service runs from (%ProgramFiles%\ThixSense\Sensordienst).</summary>
    public static string ServiceFolder => Path.Combine(ProgramFilesFolder, "ThixSense", "Sensordienst");

    /// <summary>The service's program file (a copy of ThixSense.exe).</summary>
    public static string ServiceExecutable => Path.Combine(ServiceFolder, "ThixSense.exe");

    /// <summary>
    /// The folders that must be writable by administrators only before anything is downloaded, copied or started in the service folder: the
    /// folder itself, %ProgramFiles%\ThixSense (whoever may delete or rename in it could swap the service folder) and %ProgramFiles%.
    /// </summary>
    internal static IReadOnlyList<string> GuardedFolders => [ServiceFolder, Path.GetDirectoryName(ServiceFolder)!, ProgramFilesFolder];

    private static string ProgramFilesFolder => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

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
            return new SensorServiceStatus(SensorServiceState.NotInstalled, false, null, F("Der Zustand des Sensordienstes ist unbekannt: {0}", "The state of the sensor service is unknown: {0}", exception.Message));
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

    /// <summary>
    /// The part of ThixSense's uninstall that needs administrator rights (<see cref="InstallService.Uninstall"/> calls it while its program file
    /// still exists): when the service is installed or ThixSense's PawnIO is left, one elevated job removes the service, its folder (and
    /// %ProgramFiles%\ThixSense when empty), the PawnIO ThixSense installed and ThixSense's key in HKLM – one UAC prompt (none when this process is
    /// elevated already). The service serves every account of this computer, so the prompt is the question. Null when there is nothing to
    /// remove; never throws – a declined prompt or a failure is a result with Success false and the reason.
    /// </summary>
    public static async Task<ElevatedResult?> UninstallAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
        {
            return null;
        }

        var status = GetStatus();
        if (!status.IsInstalled && !status.IsDriverRemovable)
        {
            return null;
        }

        try
        {
            return await RunAsync(ElevatedJobKind.UninstallSensorService, executablePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"The sensor service was not removed: {exception.Message}");
            return new ElevatedResult(false, exception.Message);
        }
    }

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
                ElevatedJobKind.UninstallSensorService => Uninstall(machine),
                _ => new ElevatedResult(false, T("Diesen Auftrag gibt es nicht.", "This job does not exist.")),
            };
        }
        catch (OperationCanceledException exception)
        {
            // a program ran past its time and was ended (ProcessRunner)
            Log.Error($"The sensor service job {job.Kind} timed out", exception);
            return new ElevatedResult(false, T("Ein Programm des Auftrags antwortete nicht rechtzeitig und wurde beendet – bitte später noch einmal versuchen.",
                "A program of the job did not answer in time and was ended – please try again later."));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException
                                              or BusinessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            Log.Error($"The sensor service job {job.Kind} failed", exception);
            return new ElevatedResult(false, exception.Message);
        }
    }

    /// <summary>
    /// The build number of a ThixSense version ("0.1.42-20261202" → 42, "nightly-43-20261202" → 43 – CI's run number, the same counter for both
    /// channels); null for a local build ("local-20261202") or anything else.
    /// </summary>
    internal static int? BuildNumberOf(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var text = version.Trim().Split('+')[0];
        var parts = text.Split('-');
        if (parts[0] == "nightly")
        {
            return parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var nightly) && nightly > 0 ? nightly : null;
        }

        var numbers = parts[0].Split('.');
        return numbers.Length == 3 && int.TryParse(numbers[2], NumberStyles.None, CultureInfo.InvariantCulture, out var build) && build > 0 ? build : null;
    }

    /// <summary>How the service's version stands to this program's: below 0 older, 0 the same, above 0 newer; null when one of them is a local build.</summary>
    internal static int? CompareVersions(string? serviceVersion, string? appVersion)
    {
        if (serviceVersion is not null && string.Equals(serviceVersion, appVersion, StringComparison.Ordinal))
        {
            return 0;
        }

        return BuildNumberOf(serviceVersion) is { } service && BuildNumberOf(appVersion) is { } app ? service.CompareTo(app) : null;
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
                T("Der Sensordienst ist nicht eingerichtet. Ohne ihn fehlen CPU-Temperaturen, Spannungen und Mainboard-Lüfter.",
                    "The sensor service is not set up. Without it, CPU temperatures, voltages and motherboard fans are missing.")),
            ServiceRunState.Stopped or ServiceRunState.Stopping => new SensorServiceStatus(SensorServiceState.Stopped, installed, version,
                T("Der Sensordienst ist eingerichtet, läuft aber nicht.", "The sensor service is set up but not running.")),
            ServiceRunState.Starting => new SensorServiceStatus(SensorServiceState.Running, installed, version, T("Der Sensordienst startet …", "The sensor service is starting …")),
            ServiceRunState.Running => DescribeRunning(facts, installed, version),
            _ => new SensorServiceStatus(SensorServiceState.NotInstalled, installed, null, T("Der Zustand des Sensordienstes ist unbekannt.", "The state of the sensor service is unknown.")),
        };
        var installedService = status.Service is SensorServiceState.Running or SensorServiceState.Stopped or SensorServiceState.Outdated;
        return status with
        {
            DriverVersion = driverVersion,
            IsDriverLoaded = facts.Hello?.PawnIoLoaded == true,
            IsDriverRemovable = installed && facts.PawnIoOurs,
            // only an older service is offered the update: a newer one (another account's ThixSense updated it) is never downgraded
            IsUpdateAvailable = installedService && version is not null
                                && (CompareVersions(version, AppInfo.Version) is { } order ? order < 0 : version != AppInfo.Version),
        };
    }

    private static SensorServiceStatus DescribeRunning(SensorServiceFacts facts, bool driverInstalled, string? version)
    {
        switch (facts.Answer)
        {
            case ServiceAvailability.Outdated:
                return new SensorServiceStatus(SensorServiceState.Outdated, driverInstalled, version,
                    T("Der Sensordienst ist veraltet und wird nicht genutzt – bitte aktualisieren.", "The sensor service is outdated and not used – please update it."));
            case ServiceAvailability.Newer:
                return new SensorServiceStatus(SensorServiceState.Newer, driverInstalled, version,
                    T("Der Sensordienst ist neuer als dieses ThixSense und wird nicht genutzt – bitte ThixSense aktualisieren (Einstellungen › Updates).",
                        "The sensor service is newer than this ThixSense and not used – please update ThixSense (Settings › Updates)."));
        }

        if (facts.Answer != ServiceAvailability.Connected || facts.Hello is not { } hello)
        {
            return new SensorServiceStatus(SensorServiceState.Running, driverInstalled, version, T("Der Sensordienst läuft, antwortet aber (noch) nicht.", "The sensor service is running but not answering (yet)."));
        }

        if (hello.Error is { Length: > 0 } error)
        {
            return new SensorServiceStatus(SensorServiceState.Running, driverInstalled, version,
                F("Der Sensordienst läuft (Version {0}), kann die Sensoren aber nicht lesen ({1}) – er versucht es jede Minute erneut.",
                    "The sensor service is running (version {0}) but cannot read the sensors ({1}) – it tries again every minute.", hello.Version, error));
        }

        return new SensorServiceStatus(SensorServiceState.Running, driverInstalled, version, hello.PawnIoLoaded
            ? F("Der Sensordienst läuft (Version {0}) und liest alle Sensoren.", "The sensor service is running (version {0}) and reads every sensor.", hello.Version)
            : driverInstalled
                ? F("Der Sensordienst läuft (Version {0}), PawnIO ist aber nicht geladen – ein Neustart von Windows hilft meist.",
                    "The sensor service is running (version {0}), but PawnIO is not loaded – restarting Windows usually helps.", hello.Version)
                : F("Der Sensordienst läuft (Version {0}), aber PawnIO fehlt – keine CPU-Temperaturen, Spannungen und Mainboard-Lüfter.",
                    "The sensor service is running (version {0}), but PawnIO is missing – no CPU temperatures, voltages or motherboard fans.", hello.Version));
    }

    private static Task<ElevatedResult> RunAsync(ElevatedJobKind kind, string executablePath, CancellationToken cancellationToken)
    {
        if (ElevationService.Installs(kind))
        {
            AccessPolicy.EnsureSensorServiceAllowed();
        }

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
        if (EnsureAdminOnlyFolders(machine) is { } unsafeFolder)
        {
            return unsafeFolder;
        }

        var existed = machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled;
        if (existed && KeepNewerService(machine) is { } kept)
        {
            return kept;
        }

        var driver = EnsurePawnIo(machine);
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

        EnsureSucceeded(created, T("einrichten", "set up"));
        foreach (var arguments in SettingArguments())
        {
            EnsureSucceeded(Sc(arguments), T("einstellen", "configured"));
        }

        machine.SetServiceEnvironment(ServiceName, ServiceEnvironment());
        StartService();
        return new ElevatedResult(true, Join(T("Der Sensordienst ist eingerichtet und läuft.", "The sensor service is set up and running."), driver.Message))
        {
            NeedsAttention = !driver.Success || driver.NeedsRestart,
        };
    }

    private static ElevatedResult Update(ISensorServiceMachine machine)
    {
        if (machine.QueryService(ServiceName).State == ServiceRunState.NotInstalled)
        {
            return Install(machine);
        }

        if (EnsureAdminOnlyFolders(machine) is { } unsafeFolder)
        {
            return unsafeFolder;
        }

        if (KeepNewerService(machine) is { } kept)
        {
            return kept;
        }

        StopService(machine);
        if (CopyProgram(machine, restartOldService: true) is { } failed)
        {
            return failed;
        }

        EnsureSucceeded(Sc(ConfigArguments(ServiceExecutable)), T("einstellen", "configured"));
        machine.SetServiceEnvironment(ServiceName, ServiceEnvironment());
        StartService();
        return new ElevatedResult(true, T("Der Sensordienst ist aktualisiert und läuft.", "The sensor service is updated and running."));
    }

    private static ElevatedResult Remove(ISensorServiceMachine machine)
    {
        RemoveServiceAndFolder(machine);
        var driverNote = machine.PawnIoVersion() is not null && machine.IsPawnIoOurs
            ? T("PawnIO bleibt eingerichtet (Einstellungen › Sensoren: entfernen).", "PawnIO stays set up (Settings › Sensors: remove).")
            : null;
        return new ElevatedResult(true, Join(T("Der Sensordienst ist entfernt.", "The sensor service is removed."), driverNote));
    }

    /// <summary>
    /// The uninstall of ThixSense: the service and its folders, the PawnIO ThixSense installed (another program's stays) and – once PawnIO is
    /// not ThixSense's any more – ThixSense's key in HKLM. A PawnIO that could not be removed keeps the marker (a later ThixSense still offers it).
    /// </summary>
    private static ElevatedResult Uninstall(ISensorServiceMachine machine)
    {
        RemoveServiceAndFolder(machine);
        var removed = T("Der Sensordienst ist entfernt.", "The sensor service is removed.");
        if (machine.PawnIoVersion() is not null && machine.IsPawnIoOurs)
        {
            // the service is gone (deleted, maybe only marked for deletion): never started again around the PawnIO uninstaller
            var driver = RemoveDriver(machine, restartService: false);
            if (!driver.Success)
            {
                return new ElevatedResult(false, Join(removed, driver.Message));
            }

            machine.DeleteMachineKey();
            return new ElevatedResult(true, Join(removed, driver.Message)) { NeedsAttention = driver.NeedsAttention };
        }

        machine.DeleteMachineKey();
        return new ElevatedResult(true, removed);
    }

    /// <summary>Stops and deletes the service, deletes its folder and %ProgramFiles%\ThixSense when nothing else is left in it.</summary>
    private static void RemoveServiceAndFolder(ISensorServiceMachine machine)
    {
        if (machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled)
        {
            StopService(machine);
            var deleted = Sc(["delete", ServiceName]);
            if (deleted.ExitCode is not (0 or 1060 or 1072))
            {
                EnsureSucceeded(deleted, T("entfernen", "removed"));
            }
        }

        machine.DeleteFolder(ServiceFolder);
        machine.DeleteFolderIfEmpty(Path.GetDirectoryName(ServiceFolder)!);
    }

    private static ElevatedResult InstallDriver(ISensorServiceMachine machine)
    {
        if (EnsureAdminOnlyFolders(machine) is { } unsafeFolder)
        {
            return unsafeFolder;
        }

        var driver = EnsurePawnIo(machine);
        if (driver.Success && machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled)
        {
            // the service opens LibreHardwareMonitor anew – now with the driver
            StopService(machine);
            StartService();
        }

        return new ElevatedResult(driver.Success, driver.Message ?? T("PawnIO ist eingerichtet.", "PawnIO is set up.")) { NeedsAttention = driver.NeedsRestart };
    }

    /// <summary>
    /// Removes the PawnIO ThixSense installed with PawnIO's own uninstaller. <paramref name="restartService"/>: the service (it holds the driver open)
    /// is stopped around it and started again – not in the uninstall of ThixSense, where the service was deleted just before.
    /// </summary>
    private static ElevatedResult RemoveDriver(ISensorServiceMachine machine, bool restartService = true)
    {
        if (machine.PawnIoVersion() is null)
        {
            machine.IsPawnIoOurs = false;
            return new ElevatedResult(true, T("PawnIO ist nicht eingerichtet.", "PawnIO is not set up."));
        }

        if (!machine.IsPawnIoOurs)
        {
            return new ElevatedResult(false,
                T("PawnIO wurde nicht von ThixSense eingerichtet – andere Programme (FanControl, LibreHardwareMonitor) nutzen es vielleicht. Entfernen über „Installierte Apps“ von Windows.",
                    "PawnIO was not set up by ThixSense – other programs (FanControl, LibreHardwareMonitor) may use it. Remove it in Windows’ “Installed apps”."));
        }

        if (UninstallerOf(machine.PawnIoUninstallString()) is not { } uninstaller)
        {
            return new ElevatedResult(false, T("Das Deinstallationsprogramm von PawnIO wurde nicht gefunden.", "PawnIO’s uninstaller was not found."));
        }

        var serviceInstalled = restartService && machine.QueryService(ServiceName).State != ServiceRunState.NotInstalled;
        if (serviceInstalled)
        {
            // the service holds the driver open
            StopService(machine);
        }

        ProcessResult result;
        try
        {
            result = ProcessRunner.Run(uninstaller, ["-uninstall", "-silent"], SetupTimeout);
        }
        catch (OperationCanceledException)
        {
            return new ElevatedResult(false, T("Die Deinstallation von PawnIO antwortete nicht in 5 Minuten und wurde beendet.",
                "PawnIO’s uninstaller did not answer within 5 minutes and was ended."));
        }
        finally
        {
            if (serviceInstalled)
            {
                StartService();
            }
        }

        if (result.ExitCode is not (0 or 3010))
        {
            return new ElevatedResult(false, F("Die Deinstallation von PawnIO endete mit Code {0}.", "PawnIO’s uninstaller ended with code {0}.", result.ExitCode));
        }

        machine.IsPawnIoOurs = false;
        return result.ExitCode == 3010
            ? new ElevatedResult(true, T("PawnIO ist entfernt – ein Neustart ist nötig.", "PawnIO is removed – a restart is needed.")) { NeedsAttention = true }
            : new ElevatedResult(true, T("PawnIO ist entfernt.", "PawnIO is removed."));
    }

    /// <summary>
    /// PawnIO when it is missing: the pinned release downloaded into the admin-only service folder, size and SHA-256 checked on the open file
    /// (kept open until the setup ran), "-install -silent" (0 or 3010 = reboot needed), ThixSense's marker set. A PawnIO ≥ 2.0 of another program
    /// is left alone; an older one is reported ("veraltet"), never upgraded.
    /// </summary>
    private static (bool Success, string? Message, bool NeedsRestart) EnsurePawnIo(ISensorServiceMachine machine)
    {
        var release = PawnIoReleaseForTests ?? PawnIoRelease.Pinned;
        if (machine.PawnIoVersion() is { } installed)
        {
            return installed >= PawnIoRelease.Minimum
                ? (true, null, false)
                : (false, F("PawnIO {0} ist veraltet – bitte von https://pawnio.eu aktualisieren.", "PawnIO {0} is outdated – please update it from https://pawnio.eu.",
                    installed.ToString(3)), false);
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
                return (false, F("PawnIO konnte nicht geladen werden ({0}) – es lässt sich auch von https://pawnio.eu einrichten.",
                    "PawnIO could not be downloaded ({0}) – you can also set it up from https://pawnio.eu.", exception.Message), false);
            }

            ProcessResult result;
            using (var file = machine.OpenRead(setup))
            {
                if (!release.Matches(file))
                {
                    return (false, T("Die geladene PawnIO-Datei stimmt nicht (Größe oder Prüfsumme) – nichts ausgeführt.",
                        "The downloaded PawnIO file does not match (size or checksum) – nothing was done."), false);
                }

                // the file stays open (nobody can swap it) until the setup has started and ended
                try
                {
                    result = ProcessRunner.Run(setup, ["-install", "-silent"], SetupTimeout);
                }
                catch (OperationCanceledException)
                {
                    return (false, T("Das PawnIO-Setup antwortete nicht in 5 Minuten und wurde beendet – PawnIO lässt sich auch von https://pawnio.eu einrichten.",
                        "The PawnIO setup did not answer within 5 minutes and was ended – you can also set up PawnIO from https://pawnio.eu."), false);
                }
            }

            if (result.ExitCode is not (0 or 3010))
            {
                return (false, F("Das PawnIO-Setup endete mit Code {0}.", "The PawnIO setup ended with code {0}.", result.ExitCode), false);
            }

            machine.IsPawnIoOurs = true;
            return result.ExitCode == 3010
                ? (true, T("PawnIO ist eingerichtet – ein Neustart ist nötig.", "PawnIO is set up – a restart is needed."), true)
                : (true, T("PawnIO ist eingerichtet.", "PawnIO is set up."), false);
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
                ? F("Der Sensordienst ließ sich nicht ersetzen ({0}) – der bisherige läuft weiter.", "The sensor service could not be replaced ({0}) – the previous one keeps running.",
                    exception.Message)
                : F("Der Sensordienst ließ sich nicht kopieren ({0}).", "The sensor service could not be copied ({0}).", exception.Message));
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
            throw new BusinessException(T("Der Sensordienst hält nicht an – bitte später noch einmal versuchen.", "The sensor service does not stop – please try again later."));
        }
    }

    private static void StartService()
    {
        var started = Sc(["start", ServiceName]);
        if (started.ExitCode is not (0 or 1056))
        {
            EnsureSucceeded(started, T("starten", "started"));
        }
    }

    private static ProcessResult Sc(IReadOnlyList<string> arguments)
    {
        ProcessResult result;
        try
        {
            result = ProcessRunner.Run(ScProgram, arguments, ScTimeout);
        }
        catch (OperationCanceledException)
        {
            throw new BusinessException(F("sc.exe antwortete nicht rechtzeitig ({0}) – bitte später noch einmal versuchen.", "sc.exe did not answer in time ({0}) – please try again later.",
                arguments[0]));
        }

        Log.Info($"sc {string.Join(' ', arguments.Take(2))}: {result.ExitCode}");
        return result;
    }

    /// <summary>
    /// Creates the service folder and checks it and every folder above it up to %ProgramFiles% (<see cref="GuardedFolders"/>) before anything is
    /// downloaded, copied or started there; a folder someone else than the administrators may write ends the job (null: all safe).
    /// </summary>
    private static ElevatedResult? EnsureAdminOnlyFolders(ISensorServiceMachine machine)
    {
        machine.CreateFolder(ServiceFolder);
        foreach (var folder in GuardedFolders)
        {
            if (!machine.IsAdminOnly(folder))
            {
                return new ElevatedResult(false, F("Der Ordner {0} ist nicht nur für Administratoren beschreibbar – der Sensordienst wird dort nicht eingerichtet.",
                    "The folder {0} is writable by others than administrators – the sensor service is not set up there.", folder));
            }
        }

        return null;
    }

    /// <summary>
    /// The installed service is newer than this program (another account's ThixSense updated it): never replaced by an older one – it is only
    /// started (it may have been stopped). Null when it may be replaced.
    /// </summary>
    private static ElevatedResult? KeepNewerService(ISensorServiceMachine machine)
    {
        var installed = machine.ProgramVersion(ServiceExecutable);
        if (CompareVersions(installed, AppInfo.Version) is not > 0)
        {
            return null;
        }

        StartService();
        return new ElevatedResult(true,
            F("Der Sensordienst (Version {0}) ist neuer als dieses ThixSense ({1}) und bleibt, wie er ist – er läuft. Bitte ThixSense aktualisieren.",
                "The sensor service (version {0}) is newer than this ThixSense ({1}) and stays as it is – it is running. Please update ThixSense.", installed, AppInfo.Version))
        {
            NeedsAttention = true,
        };
    }

    /// <summary><paramref name="what"/>: the verb in the language in force ("einrichten" / "set up").</summary>
    private static void EnsureSucceeded(ProcessResult result, string what)
    {
        if (result.ExitCode != 0)
        {
            throw new BusinessException(F("Der Sensordienst ließ sich nicht {0} (sc.exe: {1} {2}).", "The sensor service could not be {0} (sc.exe: {1} {2}).",
                what, result.ExitCode, result.Message));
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
