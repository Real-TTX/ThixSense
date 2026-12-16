using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict ThixSense with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\ThixSense (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.thixsense (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration   the settings are read-only (alerts and logs stay possible)
///   DisableCloud        no connection to MatCloud (nothing leaves the computer)
///   DisableUpdates      no update check, no update installation
///   DisableLogging      no sensor log is written (the values are only shown)
///   DisableSensorService  the sensor service (Windows: LocalSystem service + PawnIO driver) is never installed by ThixSense
///   DisableStatusSharing  this computer never writes its status (summary, values) to the cloud
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.thixsense";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\ThixSense";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsLoggingDisabled => _readPolicy("DisableLogging");

    public static bool IsSensorServiceDisabled => _readPolicy("DisableSensorService");

    public static bool IsStatusSharingDisabled => _readPolicy("DisableStatusSharing");

    /// <summary>The names of the policies (the advanced settings tab names them).</summary>
    public static IReadOnlyList<string> Names { get; } =
        ["LockConfiguration", "DisableCloud", "DisableUpdates", "DisableLogging", "DisableSensorService", "DisableStatusSharing"];

    /// <summary>Whether any policy is set (the settings page says so).</summary>
    public static bool IsAnySet => Names.Any(_readPolicy);

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).",
                "The settings were locked by an administrator (policy LockConfiguration)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).",
                "Cloud sync was turned off by an administrator (policy DisableCloud)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).",
                "Updates were turned off by an administrator (policy DisableUpdates)."));
        }
    }

    public static void EnsureLoggingAllowed()
    {
        if (IsLoggingDisabled)
        {
            throw new BusinessException(T("Sensorprotokolle wurden von einem Administrator deaktiviert (Richtlinie DisableLogging).",
                "Sensor logs were turned off by an administrator (policy DisableLogging)."));
        }
    }

    public static void EnsureSensorServiceAllowed()
    {
        if (IsSensorServiceDisabled)
        {
            throw new BusinessException(T("Der Sensordienst darf auf diesem Computer nicht eingerichtet werden (Richtlinie DisableSensorService).",
                "The sensor service may not be set up on this computer (policy DisableSensorService)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}
