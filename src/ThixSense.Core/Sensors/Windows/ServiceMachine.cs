using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// What the elevated job of the sensor service does to this computer besides sc.exe and the PawnIO setup (those run through
/// <see cref="ProcessRunner"/>): copy its own program, delete the folder, write the service's environment, read the service and PawnIO's state,
/// download. Tests give a fake that records the calls – no test installs anything.
/// </summary>
internal interface ISensorServiceMachine
{
    /// <summary>The program file of THIS (elevated) process – the image UAC showed; never a path from the job.</summary>
    string OwnProgramPath { get; }

    /// <summary>Copies <see cref="OwnProgramPath"/> to <paramref name="target"/> (its folder created; a running old copy waited for).</summary>
    void CopyOwnProgram(string target);

    void CreateFolder(string folder);

    /// <summary>Whether only administrators, SYSTEM and TrustedInstaller can write the folder (a SYSTEM service never runs from a folder a user can write).</summary>
    bool IsAdminOnly(string folder);

    void DeleteFolder(string folder);

    /// <summary>Deletes the folder when it exists and holds nothing (%ProgramFiles%\ThixSense after the service folder went).</summary>
    void DeleteFolderIfEmpty(string folder);

    void DeleteFile(string path);

    /// <summary>The ThixSense version of a program file ("0.1.42-20261202"; null when it does not exist).</summary>
    string? ProgramVersion(string path);

    /// <summary>Deletes ThixSense's key in HKLM (SOFTWARE\ThixSense\SensorService with the PawnIO marker, and SOFTWARE\ThixSense when empty).</summary>
    void DeleteMachineKey();

    Stream OpenRead(string path);

    /// <summary>Downloads <paramref name="url"/> into <paramref name="target"/>.</summary>
    void Download(Uri url, string target);

    /// <summary>The service's Environment value (REG_MULTI_SZ) in HKLM\SYSTEM\CurrentControlSet\Services\&lt;name&gt;.</summary>
    void SetServiceEnvironment(string serviceName, IReadOnlyList<string> variables);

    ServiceQuery QueryService(string serviceName);

    /// <summary>Waits until the service stopped (or is gone); false after <paramref name="timeout"/>.</summary>
    bool WaitForServiceStopped(string serviceName, TimeSpan timeout);

    Version? PawnIoVersion();

    string? PawnIoUninstallString();

    /// <summary>ThixSense's marker that it installed PawnIO itself.</summary>
    bool IsPawnIoOurs { get; set; }
}

/// <summary>The real machine (Windows, run only by the elevated job).</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsServiceMachine : ISensorServiceMachine
{
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(3);

    public string OwnProgramPath => Environment.ProcessPath ?? throw new InvalidOperationException("The program path of this process is unknown.");

    public void CopyOwnProgram(string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".new";
        // the source is opened so that nobody can change it while it is copied
        using (var source = new FileStream(OwnProgramPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var copy = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            source.CopyTo(copy);
        }

        Retry(() => File.Move(temporary, target, overwrite: true), $"{target} is still in use");
    }

    public void CreateFolder(string folder) => Directory.CreateDirectory(folder);

    public void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Retry(() => Directory.Delete(folder, recursive: true), $"{folder} is still in use");
        }
    }

    public void DeleteFolderIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            Retry(() => File.Delete(path), $"{path} is still in use");
        }
    }

    public string? ProgramVersion(string path) => File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).ProductVersion : null;

    public void DeleteMachineKey()
    {
        Registry.LocalMachine.DeleteSubKeyTree(PawnIoState.MarkerKey, throwOnMissingSubKey: false);
        var parent = PawnIoState.MarkerKey[..PawnIoState.MarkerKey.LastIndexOf('\\')];
        bool isEmpty;
        using (var remaining = Registry.LocalMachine.OpenSubKey(parent))
        {
            isEmpty = remaining is { SubKeyCount: 0, ValueCount: 0 };
        }

        if (isEmpty)
        {
            Registry.LocalMachine.DeleteSubKey(parent, throwOnMissingSubKey: false);
        }
    }

    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    public void Download(Uri url, string target)
    {
        using var http = new HttpClient { Timeout = DownloadTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixSense/{AppInfo.Version}");
        using var response = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        using var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        response.Content.CopyTo(file, null, CancellationToken.None);
    }

    public void SetServiceEnvironment(string serviceName, IReadOnlyList<string> variables)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", writable: true)
                        ?? throw new IOException($"The service {serviceName} has no registry key.");
        key.SetValue("Environment", variables.ToArray(), RegistryValueKind.MultiString);
    }

    public ServiceQuery QueryService(string serviceName) => ServiceControl.Query(serviceName);

    public bool WaitForServiceStopped(string serviceName, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (ServiceControl.Query(serviceName).State is ServiceRunState.Stopped or ServiceRunState.NotInstalled)
            {
                return true;
            }

            Thread.Sleep(250);
        }

        return false;
    }

    public Version? PawnIoVersion() => PawnIoState.InstalledVersion();

    public string? PawnIoUninstallString() => PawnIoState.UninstallString();

    public bool IsPawnIoOurs
    {
        get => PawnIoState.IsInstalledByThixSense();
        set
        {
            if (value)
            {
                using var key = Registry.LocalMachine.CreateSubKey(PawnIoState.MarkerKey, writable: true);
                key.SetValue(PawnIoState.MarkerValue, 1, RegistryValueKind.DWord);
                return;
            }

            using var existing = Registry.LocalMachine.OpenSubKey(PawnIoState.MarkerKey, writable: true);
            existing?.DeleteValue(PawnIoState.MarkerValue, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// The elevated job follows no junction or link a user made (Windows 11's redirection guard, ProcessRedirectionTrustPolicy): the job file and its
    /// result lie in the user's folder. Older Windows has no such policy – the call fails quietly.
    /// </summary>
    public static void EnableRedirectionGuard()
    {
        var policy = 1;
        if (!WindowsNative.SetProcessMitigationPolicy(16, ref policy, sizeof(int)))
        {
            Log.Info("The redirection guard is not available on this Windows.");
        }
    }

    /// <summary>Whether the folder can be written only by administrators and SYSTEM (the service folder must never be the user's).</summary>
    public bool IsAdminOnly(string folder) => IsWritableOnlyByAdministrators(folder);

    /// <summary>
    /// No allow entry grants a right to write, delete or change the folder to anyone but Administrators, SYSTEM, TrustedInstaller and CREATOR OWNER
    /// (the owner of what an administrator creates is the Administrators group) – the generic rights of inherited entries included.
    /// </summary>
    public static bool IsWritableOnlyByAdministrators(string folder)
    {
        var security = new DirectoryInfo(folder).GetAccessControl();
        var adminLike = new[]
        {
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"), // TrustedInstaller
            new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null),
        };
        const FileSystemRights genericAll = (FileSystemRights)0x10000000;
        const FileSystemRights genericWrite = (FileSystemRights)0x40000000;
        const FileSystemRights writeRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete | FileSystemRights.ChangePermissions
                                             | FileSystemRights.TakeOwnership | FileSystemRights.WriteAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles
                                             | genericAll | genericWrite;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writeRights) != 0
                                                                 && !adminLike.Contains((SecurityIdentifier)rule.IdentityReference))
            {
                return false;
            }
        }

        return true;
    }

    private static void Retry(Action action, string what)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 20)
            {
                if (attempt == 1)
                {
                    Log.Info($"{what}: waiting ({exception.Message})");
                }

                Thread.Sleep(500);
            }
        }
    }
}
