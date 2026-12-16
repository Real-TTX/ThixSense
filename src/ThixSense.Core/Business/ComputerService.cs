using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// The computers of the account (the page "Geräte"): this computer's id (stable – a hash of the machine id, never the id itself), its status
/// (<see cref="ComputerEntry"/>: name, system, summary, the values of the roles, last seen, version) written every
/// <see cref="AppSettings.ShareStatusMinutes"/> while it is connected to the cloud, and the entries of the other computers that came through the
/// sync. A computer writes only its own entry; removing one deletes its entry everywhere (it comes back when that computer writes again).
/// </summary>
public static class ComputerService
{
    private static readonly object Gate = new();
    private static Guid? _thisComputerId;
    private static Guid? _idForTests;
    private static Timer? _timer;
    private static DateTimeOffset _lastShared = DateTimeOffset.MinValue;

    /// <summary>The id of this computer in the cloud: a GUID from SHA-256 of "ThixSense:" + the machine id (Windows MachineGuid, macOS IOPlatformUUID).</summary>
    public static Guid ThisComputerId
    {
        get
        {
            if (_idForTests is { } id)
            {
                return id;
            }

            lock (Gate)
            {
                return _thisComputerId ??= IdFrom(ReadMachineId() ?? AppInfo.MachineName);
            }
        }
    }

    /// <summary>Whether this computer writes its status now: connected, sharing on (setting not "aus") and no policy against it.</summary>
    public static bool IsSharing =>
        SettingsService.Get().Cloud.IsConnected && SettingsService.Get().ShareStatusMinutes > 0 && !AccessPolicy.IsStatusSharingDisabled && !AccessPolicy.IsCloudDisabled;

    /// <summary>The computers of the account as this computer knows them (this one first, then by name); they come through the sync.</summary>
    public static IReadOnlyList<ComputerEntry> List()
    {
        var thisId = ThisComputerId;
        return SenseStore.Load<ComputerEntry>()
            .OrderByDescending(entry => entry.Id == thisId)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static ComputerEntry? Get(Guid id) => SenseStore.Find<ComputerEntry>(id);

    /// <summary>The status of this computer as it would be written now (the current snapshot of the hub and the system summary).</summary>
    public static ComputerEntry BuildThisComputer()
    {
        var snapshot = SensorHub.Current;
        var summary = SystemInfoService.Get();
        var values = new Dictionary<SensorRole, SensorValue>();
        foreach (var role in Enum.GetValues<SensorRole>().Where(role => role != SensorRole.None))
        {
            if (snapshot.Catalog.FindRole(role) is { } sensor && snapshot.ValueOf(sensor.Key) is { } value && double.IsFinite(value))
            {
                values[role] = new SensorValue(Math.Round(value, 3), sensor.Kind);
            }
        }

        var now = AppClock.Stamp();
        var existing = Get(ThisComputerId);
        return new ComputerEntry
        {
            Id = ThisComputerId,
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
            Name = summary.Computer?.Name ?? AppInfo.MachineName,
            Os = summary.Os is { } os ? string.Join(" ", new[] { os.Name, os.Version }.Where(part => !string.IsNullOrEmpty(part))) : AppInfo.PlatformName,
            Model = summary.Computer?.Model ?? "",
            Cpu = summary.Cpu?.Name ?? "",
            Gpu = summary.Gpus.FirstOrDefault()?.Name ?? "",
            MemoryGb = summary.Memory is { } memory ? Math.Round(memory.TotalBytes / 1024d / 1024 / 1024, 1) : 0,
            Summary = summary,
            Values = values,
            LastSeen = now,
            AppVersion = AppInfo.Version,
        };
    }

    /// <summary>Writes the status of this computer now (when <see cref="IsSharing"/>); the sync takes it to the cloud. Returns whether it wrote.</summary>
    public static bool ShareNow()
    {
        if (!IsSharing)
        {
            return false;
        }

        var entry = BuildThisComputer();
        SenseStore.Save(entry);
        _lastShared = entry.LastSeen;
        DataEvents.Raise(EntityKind.Computer, entry.Id);
        SyncService.Kick();
        return true;
    }

    /// <summary>Removes a computer from the account's list (its entry is deleted everywhere; it comes back when that computer writes again).</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureCloudAllowed();
        if (Get(id) is null)
        {
            throw new BusinessException(T("Diesen Computer gibt es nicht mehr.", "This computer no longer exists."));
        }

        SenseStore.Delete(EntityKind.Computer, id, AppClock.Stamp(), keepTombstone: true);
        DataEvents.Raise(EntityKind.Computer, id);
        SyncService.Kick();
    }

    /// <summary>Starts writing the status every <see cref="AppSettings.ShareStatusMinutes"/> (checked every 30 s; the first one soon after the start).</summary>
    public static void Start()
    {
        lock (Gate)
        {
            _timer ??= new Timer(_ => ShareIfDue(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>Tests and snapshots: a fixed id for this computer (null: the real one again).</summary>
    internal static void UseComputerIdForTests(Guid? id) => _idForTests = id;

    /// <summary>The id of a machine id (the same machine id always gives the same GUID).</summary>
    internal static Guid IdFrom(string machineId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("ThixSense:" + machineId.Trim().ToLowerInvariant()));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static void ShareIfDue()
    {
        try
        {
            var minutes = SettingsService.Get().ShareStatusMinutes;
            if (minutes > 0 && AppClock.UtcNow - _lastShared >= TimeSpan.FromMinutes(minutes))
            {
                ShareNow();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"The status of this computer could not be written: {exception.Message}");
        }
    }

    private static string? ReadMachineId()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return ReadWindowsMachineGuid();
            }

            if (OperatingSystem.IsMacOS())
            {
                var result = ProcessRunner.Run("/usr/sbin/ioreg", ["-rd1", "-c", "IOPlatformExpertDevice"], TimeSpan.FromSeconds(5));
                var line = result.Output.Split('\n').FirstOrDefault(candidate => candidate.Contains("IOPlatformUUID", StringComparison.Ordinal));
                return line?.Split('"').Where(part => part.Length == 36).FirstOrDefault();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                              or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"The machine id could not be read ({exception.Message}); the computer name stands in");
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadWindowsMachineGuid()
    {
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return key?.GetValue("MachineGuid") as string;
    }
}
