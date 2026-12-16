using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows;

namespace ThixSense.Core.Business;

/// <summary>What needs administrator rights (only the sensor service and its driver; ThixSense itself never runs elevated).</summary>
public enum ElevatedJobKind
{
    InstallSensorService,
    UpdateSensorService,
    RemoveSensorService,
    InstallPawnIo,
    RemovePawnIo,

    /// <summary>The uninstall of ThixSense: the service, its folders, the PawnIO ThixSense installed and ThixSense's key in HKLM.</summary>
    UninstallSensorService,
}

/// <summary>
/// One elevated job: only WHAT to do. It names no path: the elevated side copies its own program file and computes every folder itself.
/// <see cref="Format"/> is the job file's format, <see cref="Id"/> makes every job file (and its hash) unique.
/// </summary>
public sealed record ElevatedJob(ElevatedJobKind Kind)
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The language of the program that asked ("de" / "en"): the elevated process answers in it (<see cref="ElevatedResult.Message"/>), whatever its own system says.</summary>
    public string? Language { get; init; } = CoreLanguage.IsGerman ? "de" : "en";
}

/// <summary>
/// What an elevated job answered: whether it worked and – in the language of the job, complete – what happened. <see cref="NeedsAttention"/>: it worked, but the
/// message says something to do or to know (a restart of Windows, PawnIO missing, a newer service kept).
/// </summary>
public sealed record ElevatedResult(bool Success, string Message)
{
    public bool NeedsAttention { get; init; }
}

/// <summary>
/// The one way to administrator rights (DESIGN: "what needs administrator rights"), ThixCleaner's pattern: the job is written as JSON into
/// ThixSense's temp folder and "ThixSense --elevated &lt;job.json&gt; &lt;sha256&gt;" is started with UAC (Windows, runas) or "with administrator
/// privileges" (macOS, osascript). The elevated side (<see cref="RunHost"/>) trusts nothing it reads: the hash in its command line (what UAC
/// showed) must match the file, the format and the kind must be known, the policy must allow it, the process must really be elevated – and
/// nothing but the kind is used (no path from the job). It writes &lt;job&gt;.result.json and ends. A declined prompt (1223) is a
/// <see cref="BusinessException"/> "Abgebrochen …".
/// </summary>
public static class ElevationService
{
    /// <summary>The argument of the elevated program: "--elevated &lt;job.json&gt; &lt;sha256&gt;".</summary>
    public const string HostArgument = "--elevated";

    /// <summary>Windows' ERROR_CANCELLED: the person declined the UAC prompt.</summary>
    public const int DeclinedCode = 1223;

    private static string DeclinedMessage => T("Abgebrochen – ohne Administratorrechte kann der Sensordienst nicht eingerichtet werden.",
        "Canceled – the sensor service cannot be set up without administrator rights.");

    private static string DeclinedRemovalMessage => T("Abgebrochen – ohne Administratorrechte lassen sich der Sensordienst und PawnIO nicht entfernen.",
        "Canceled – the sensor service and PawnIO cannot be removed without administrator rights.");

    /// <summary>Tests answer instead of UAC (the whole job).</summary>
    internal static Func<ElevatedJob, ElevatedResult>? ForTests { get; set; }

    /// <summary>Tests: starts "the elevated program" (program, arguments → exit code; may throw Win32Exception 1223 like a declined prompt).</summary>
    internal static Func<string, IReadOnlyList<string>, int>? LauncherForTests { get; set; }

    /// <summary>Tests: whether this process counts as elevated.</summary>
    internal static Func<bool>? IsElevatedForTests { get; set; }

    /// <summary>Whether this process has administrator rights (it should not: ThixSense runs as the user).</summary>
    public static bool IsElevated
    {
        get
        {
            if (IsElevatedForTests is { } elevated)
            {
                return elevated();
            }

            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }

            return Environment.IsPrivilegedProcess;
        }
    }

    /// <summary>
    /// Runs a job with administrator rights: asks the system (UAC / the password dialog of macOS) and waits for the answer. A refused request
    /// is a <see cref="BusinessException"/> ("Abgebrochen …").
    /// </summary>
    public static async Task<ElevatedResult> RunAsync(ElevatedJob job, string executablePath, CancellationToken cancellationToken = default)
    {
        EnsureAllowed(job.Kind);
        if (ForTests is { } answer)
        {
            return answer(job);
        }

        Directory.CreateDirectory(AppPaths.TempDirectory);
        var jobFile = Path.Combine(AppPaths.TempDirectory, $"elevated-{job.Id:N}.json");
        var resultFile = ResultFileOf(jobFile);
        var json = JsonSerializer.Serialize(job, SenseStore.Json);
        await File.WriteAllTextAsync(jobFile, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        try
        {
            int exitCode;
            try
            {
                exitCode = await LaunchAsync(executablePath, [HostArgument, jobFile, HashOf(json)], cancellationToken).ConfigureAwait(false);
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == DeclinedCode)
            {
                throw new BusinessException(DeclinedMessageOf(job.Kind));
            }

            if (exitCode == DeclinedCode && !File.Exists(resultFile))
            {
                throw new BusinessException(DeclinedMessageOf(job.Kind));
            }

            return ReadResult(resultFile) ?? new ElevatedResult(false, F("Der Auftrag endete ohne Antwort (Code {0}).", "The job ended without an answer (code {0}).", exitCode));
        }
        finally
        {
            TryDelete(jobFile);
            TryDelete(resultFile);
        }
    }

    /// <summary>
    /// The elevated side ("ThixSense --elevated &lt;job.json&gt; &lt;sha256&gt;"): checks the job (<see cref="ReadJob"/>), runs it
    /// (<see cref="SensorServiceManager.RunElevated"/>) and writes &lt;job&gt;.result.json next to it. Exit code 0 when it worked, 1 when it
    /// failed or was refused, 2 when no result could be written (a job file that is none gets no result).
    /// </summary>
    public static int RunHost(string jobFile, string expectedHash)
    {
        if (!IsJobFilePath(jobFile))
        {
            Log.Error($"The elevated job {jobFile} is no job file.");
            return 2;
        }

        // the system's redirection guard – only in a really elevated process (a test host keeps its normal behaviour)
        if (OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess)
        {
            WindowsServiceMachine.EnableRedirectionGuard();
        }

        ElevatedResult result;
        try
        {
            var job = ReadJob(File.ReadAllText(jobFile, Encoding.UTF8), expectedHash);
            UseLanguage(job.Language);
            EnsureAllowed(job.Kind);
            if (!IsElevated)
            {
                throw new BusinessException(T("Ohne Administratorrechte – nichts ausgeführt.", "Without administrator rights – nothing was done."));
            }

            Log.Info($"Elevated job {job.Kind} ({job.Id:N})");
            result = SensorServiceManager.RunElevated(job);
        }
        catch (BusinessException exception)
        {
            result = new ElevatedResult(false, exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // whatever went wrong, the caller gets a result with the reason (never only "ended without an answer")
            Log.Error("The elevated job failed", exception);
            result = new ElevatedResult(false, F("Der Auftrag ist fehlgeschlagen: {0}", "The job failed: {0}", exception.Message));
        }

        Log.Info($"Elevated job: {(result.Success ? "done" : "failed")} – {result.Message}");
        try
        {
            File.WriteAllText(ResultFileOf(jobFile), JsonSerializer.Serialize(result, SenseStore.Json), new UTF8Encoding(false));
            return result.Success ? 0 : 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("The result of the elevated job could not be written", exception);
            return 2;
        }
    }

    /// <summary>The elevated process speaks the language of the program that started it (it has no settings of its own to read).</summary>
    private static void UseLanguage(string? language)
    {
        if (language is not ("de" or "en") || CoreLanguage.IsGerman == (language == "de"))
        {
            return;
        }

        var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
        System.Globalization.CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>Whether a job installs or replaces something (the policy DisableSensorService forbids those; removing stays allowed).</summary>
    internal static bool Installs(ElevatedJobKind kind) =>
        kind is ElevatedJobKind.InstallSensorService or ElevatedJobKind.UpdateSensorService or ElevatedJobKind.InstallPawnIo;

    /// <summary>
    /// Reads and checks a job: the SHA-256 of the file must be the one of the command line (the job was not changed after the prompt), the format
    /// and the kind must be known. Every other property in the file is ignored – a job never names a path.
    /// </summary>
    internal static ElevatedJob ReadJob(string json, string expectedHash)
    {
        if (!string.Equals(HashOf(json), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Der Auftrag wurde nach der Abfrage verändert – nichts ausgeführt.", "The job was changed after the prompt – nothing was done."));
        }

        ElevatedJob? job;
        try
        {
            job = JsonSerializer.Deserialize<ElevatedJob>(json, SenseStore.Json);
        }
        catch (JsonException)
        {
            throw new BusinessException(T("Der Auftrag ist ungültig – nichts ausgeführt.", "The job is not valid – nothing was done."));
        }

        if (job is null)
        {
            throw new BusinessException(T("Der Auftrag ist leer.", "The job is empty."));
        }

        if (job.Format != ElevatedJob.CurrentFormat)
        {
            throw new BusinessException(T("Dieses Auftragsformat ist unbekannt – nichts ausgeführt.", "This job format is unknown – nothing was done."));
        }

        if (!Enum.IsDefined(job.Kind))
        {
            throw new BusinessException(T("Diesen Auftrag gibt es nicht – nichts ausgeführt.", "This job does not exist – nothing was done."));
        }

        return job;
    }

    /// <summary>The SHA-256 of the job's text (upper-case hex) – part of the command line UAC shows.</summary>
    internal static string HashOf(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    /// <summary>A job file is a full path to a .json file without ".." (the result goes next to it).</summary>
    internal static bool IsJobFilePath(string jobFile) =>
        Path.IsPathFullyQualified(jobFile)
        && jobFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        && !jobFile.Replace('\\', '/').Split('/').Contains("..");

    /// <summary>The policy DisableSensorService forbids what installs; a removal (also the uninstall of ThixSense) stays allowed.</summary>
    private static void EnsureAllowed(ElevatedJobKind kind)
    {
        if (Installs(kind))
        {
            AccessPolicy.EnsureSensorServiceAllowed();
        }
    }

    private static string DeclinedMessageOf(ElevatedJobKind kind) => Installs(kind) ? DeclinedMessage : DeclinedRemovalMessage;

    private static string ResultFileOf(string jobFile) => jobFile[..^".json".Length] + ".result.json";

    private static ElevatedResult? ReadResult(string resultFile)
    {
        try
        {
            return File.Exists(resultFile) ? JsonSerializer.Deserialize<ElevatedResult>(File.ReadAllText(resultFile), SenseStore.Json) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"The result of the elevated job could not be read: {exception.Message}");
            return null;
        }
    }

    /// <summary>Starts the elevated program and waits for it (Windows: runas; macOS: osascript "with administrator privileges").</summary>
    private static async Task<int> LaunchAsync(string executablePath, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (LauncherForTests is { } launcher)
        {
            return launcher(executablePath, arguments);
        }

        using var process = Start(executablePath, arguments);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    private static Process Start(string executablePath, IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsMacOS())
        {
            var command = string.Join(' ', new[] { executablePath }.Concat(arguments).Select(part => $"'{part.Replace("'", "'\\''", StringComparison.Ordinal)}'"));
            var script = $"do shell script \"{command.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\" with administrator privileges";
            var mac = Process.Start(new ProcessStartInfo("/usr/bin/osascript") { ArgumentList = { "-e", script }, UseShellExecute = false })
                      ?? throw new InvalidOperationException("osascript did not start");
            return mac;
        }

        var startInfo = new ProcessStartInfo(executablePath) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return Process.Start(startInfo) ?? throw new InvalidOperationException("The elevated program did not start");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"{path} could not be deleted: {exception.Message}");
        }
    }
}
