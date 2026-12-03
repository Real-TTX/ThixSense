using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>What needs administrator rights (only the sensor service and its driver; ThixSense itself never runs elevated).</summary>
public enum ElevatedJobKind
{
    InstallSensorService,
    UpdateSensorService,
    RemoveSensorService,
    InstallPawnIo,
    RemovePawnIo,
}

/// <summary>One elevated job: what to do and – for an install or update – the program file the service is copied from.</summary>
public sealed record ElevatedJob(ElevatedJobKind Kind, string? SourceExecutable = null);

/// <summary>What an elevated job answered.</summary>
public sealed record ElevatedResult(bool Success, string Message);

/// <summary>
/// The one way to administrator rights (DESIGN: "what needs administrator rights"): a job is written as JSON into the temp folder and
/// "ThixSense --elevated &lt;job.json&gt;" is started with UAC (Windows, runas) or with "with administrator privileges" (macOS, osascript); it writes
/// its result next to the job and ends. Still in work: the elevated side (<see cref="RunHost"/>) and its wiring in Program come with the sensor
/// service; today it answers that the job is not available yet.
/// </summary>
public static class ElevationService
{
    /// <summary>The argument of the elevated program: "--elevated &lt;job.json&gt;".</summary>
    public const string HostArgument = "--elevated";

    /// <summary>Tests answer instead of UAC.</summary>
    internal static Func<ElevatedJob, ElevatedResult>? ForTests { get; set; }

    /// <summary>Whether this process has administrator rights (it should not: then the job runs in process).</summary>
    public static bool IsElevated
    {
        get
        {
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
    /// is a <see cref="BusinessException"/> ("abgebrochen").
    /// </summary>
    public static async Task<ElevatedResult> RunAsync(ElevatedJob job, string executablePath, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureSensorServiceAllowed();
        if (ForTests is { } answer)
        {
            return answer(job);
        }

        Directory.CreateDirectory(AppPaths.TempDirectory);
        var jobFile = Path.Combine(AppPaths.TempDirectory, $"elevated-{Guid.NewGuid():N}.json");
        var resultFile = ResultFileOf(jobFile);
        await File.WriteAllTextAsync(jobFile, JsonSerializer.Serialize(job, SenseStore.Json), cancellationToken);
        try
        {
            using var process = Start(executablePath, jobFile);
            await process.WaitForExitAsync(cancellationToken);
            return File.Exists(resultFile)
                ? JsonSerializer.Deserialize<ElevatedResult>(await File.ReadAllTextAsync(resultFile, cancellationToken), SenseStore.Json)
                  ?? new ElevatedResult(false, "Keine Antwort.")
                : new ElevatedResult(false, $"Der Auftrag endete ohne Antwort (Code {process.ExitCode}).");
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            throw new BusinessException("Abgebrochen – ohne Administratorrechte kann der Sensordienst nicht eingerichtet werden.");
        }
        finally
        {
            File.Delete(jobFile);
            File.Delete(resultFile);
        }
    }

    /// <summary>
    /// The elevated side ("ThixSense --elevated &lt;job.json&gt;"): reads the job, runs it, writes the result next to it. Exit code 0 when it
    /// worked. Not wired into Program yet (in work).
    /// </summary>
    public static int RunHost(string jobFile)
    {
        ElevatedResult result;
        try
        {
            var job = JsonSerializer.Deserialize<ElevatedJob>(File.ReadAllText(jobFile), SenseStore.Json)
                      ?? throw new BusinessException("Der Auftrag ist leer.");
            result = SensorServiceManager.RunElevated(job);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or JsonException or UnauthorizedAccessException)
        {
            result = new ElevatedResult(false, exception.Message);
        }

        File.WriteAllText(ResultFileOf(jobFile), JsonSerializer.Serialize(result, SenseStore.Json));
        return result.Success ? 0 : 1;
    }

    private static string ResultFileOf(string jobFile) => Path.ChangeExtension(jobFile, ".result.json");

    private static Process Start(string executablePath, string jobFile)
    {
        if (OperatingSystem.IsMacOS())
        {
            var command = $"'{executablePath.Replace("'", "'\\''", StringComparison.Ordinal)}' {HostArgument} '{jobFile.Replace("'", "'\\''", StringComparison.Ordinal)}'";
            var script = $"do shell script \"{command.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\" with administrator privileges";
            return Process.Start(new ProcessStartInfo("/usr/bin/osascript") { ArgumentList = { "-e", script }, UseShellExecute = false })
                   ?? throw new InvalidOperationException("osascript did not start");
        }

        return Process.Start(new ProcessStartInfo(executablePath) { ArgumentList = { HostArgument, jobFile }, UseShellExecute = true, Verb = "runas" })
               ?? throw new InvalidOperationException("The elevated program did not start");
    }
}
