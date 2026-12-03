using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The release of PawnIO ThixSense installs (research §2): pinned in code – never "latest", never from a job file or the network. The setup is the
/// signed original from the official GitHub release; the elevated job downloads it into the admin-only service folder, checks size and SHA-256
/// and only then runs it. Update the pin consciously (gh release view -R namazso/PawnIO.Setup).
/// </summary>
internal sealed record PawnIoRelease(Version Version, Uri Url, string Sha256, long Size)
{
    public static PawnIoRelease Pinned { get; } = new(new Version(2, 2, 0),
        new Uri("https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"),
        "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032", 3_410_960);

    /// <summary>LibreHardwareMonitor's own threshold: an older PawnIO is "veraltet" (ThixSense does not upgrade another program's driver).</summary>
    public static Version Minimum { get; } = new(2, 0, 0);

    /// <summary>Whether the file is exactly this release (size first, then SHA-256 of the open stream – the caller keeps it open until it ran).</summary>
    public bool Matches(Stream file)
    {
        if (file.Length != Size)
        {
            return false;
        }

        file.Position = 0;
        var hash = Convert.ToHexStringLower(SHA256.HashData(file));
        file.Position = 0;
        return string.Equals(hash, Sha256, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// What this computer has of PawnIO – readable without rights: the uninstall entry (HKLM\…\Uninstall\PawnIO: DisplayVersion, UninstallString, the
/// same LibreHardwareMonitor reads), ThixSense's marker that it installed PawnIO itself (HKLM\SOFTWARE\ThixSense\SensorService InstalledPawnIo = 1:
/// only then "PawnIO entfernen"), and – inside the service (SYSTEM) – whether the driver's device opens.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PawnIoState
{
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";
    public const string MarkerKey = @"SOFTWARE\ThixSense\SensorService";
    public const string MarkerValue = "InstalledPawnIo";

    /// <summary>The installed version (null: not installed).</summary>
    public static Version? InstalledVersion()
    {
        var text = ReadUninstallValue("DisplayVersion");
        return Version.TryParse(text, out var version) ? version : null;
    }

    /// <summary>The uninstall command of the entry ("C:\Program Files\PawnIO\uninstall.exe" -uninstall).</summary>
    public static string? UninstallString() => ReadUninstallValue("UninstallString");

    /// <summary>Whether ThixSense installed PawnIO (only then it offers to remove it).</summary>
    public static bool IsInstalledByThixSense()
    {
        using var key = Registry.LocalMachine.OpenSubKey(MarkerKey);
        return key?.GetValue(MarkerValue) is int value && value == 1;
    }

    /// <summary>Whether the driver's device opens – only for SYSTEM and elevated administrators (its DACL), so this is the service's question.</summary>
    public static bool IsDeviceAvailable()
    {
        using var handle = WindowsNative.CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", WindowsNative.GenericRead | WindowsNative.GenericWrite,
            WindowsNative.FileShareReadWrite, 0, WindowsNative.OpenExisting, 0, 0);
        return !handle.IsInvalid;
    }

    private static string? ReadUninstallValue(string name)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(UninstallKey);
            if (key?.GetValue(name) is string value && value.Trim().Length > 0)
            {
                return value.Trim();
            }
        }

        return null;
    }
}
