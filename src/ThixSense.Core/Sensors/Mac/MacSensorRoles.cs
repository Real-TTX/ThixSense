using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>What the role assignment needs to know about this Mac beyond the sensor keys.</summary>
/// <param name="PrimaryNetworkKey">The hardware key of the primary interface ("net/en0"), null = the first one.</param>
/// <param name="InternalDiskKey">The hardware key of the internal disk ("disk/disk0"), null = the first one.</param>
/// <param name="SystemPowerKey">The sensor of the system power ("smc/PSTR"; <see cref="MacSensorRoles.SystemPowerKey"/>).</param>
internal sealed record MacRoleContext(bool IsIntel, string? PrimaryNetworkKey = null, string? InternalDiskKey = null, string? SystemPowerKey = null);

/// <summary>
/// Which sensor of a Mac carries which role (pure). Every role has a list of candidates in priority order (exact keys, or one '*' as a
/// wildcard: "gpu/*/load"); the first candidate present in the catalog wins, at most one sensor per role and one role per sensor.
/// </summary>
internal static class MacSensorRoles
{
    /// <summary>The candidates of every role, best first.</summary>
    public static IReadOnlyList<(SensorRole Role, string[] Candidates)> Candidates(MacRoleContext context)
    {
        string[] Intel(params string[] keys) => context.IsIntel ? keys : [];

        return
        [
            // Apple Silicon has no package sensor: the hottest CPU core (SMC, else the HID cluster sensors); Intel: PECI maximum, diode, proximity
            (SensorRole.CpuTemperature, ["smc/cpu-max", "hid/cpu-max", .. Intel("smc/TCXC", "smc/TCXc", "smc/TC0D", "smc/TC0E", "smc/TC0F", "smc/TCAD",
                "smc/TC0P", "smc/TC0H")]),
            (SensorRole.CpuLoad, ["mach/cpu/load/total"]),
            (SensorRole.CpuPower, ["ioreport/cpu-power", .. Intel("smc/PCPC", "smc/PCPT", "smc/PCTR", "smc/PC0C")]),
            (SensorRole.CpuClock, ["ioreport/clock/P", "ioreport/clock/M", "ioreport/clock/E"]),
            (SensorRole.GpuTemperature, ["smc/gpu-max", "hid/gpu-max", "gpu/*/temperature", .. Intel("smc/TG0D", "smc/TG0P", "smc/TGDD", "smc/TCGC")]),
            (SensorRole.GpuLoad, ["gpu/*/load"]),
            (SensorRole.GpuPower, ["ioreport/gpu-power", "gpu/*/power", .. Intel("smc/PG0R", "smc/PCPG", "smc/PCGC")]),
            (SensorRole.GpuMemoryLoad, ["gpu/*/memory-load"]),
            (SensorRole.MemoryLoad, ["mach/memory/load"]),
            (SensorRole.MemoryUsed, ["mach/memory/used"]),
            (SensorRole.DriveTemperature, ["smc/TH0x", "hid/NAND CH0 temp", "hid/NAND*", "smc/TH0a", "smc/TH0b", "smc/TH0P"]),
            (SensorRole.DriveActivity, [.. Prefixed(context.InternalDiskKey, "/activity"), "disk/*/activity"]),
            (SensorRole.NetworkDownload, [.. Prefixed(context.PrimaryNetworkKey, "/download"), "net/*/download"]),
            (SensorRole.NetworkUpload, [.. Prefixed(context.PrimaryNetworkKey, "/upload"), "net/*/upload"]),
            (SensorRole.BatteryCharge, ["battery/charge"]),
            (SensorRole.BatteryPower, ["battery/power", "smc/PPBR"]),
            (SensorRole.FanSpeed, ["smc/F0Ac", "smc/F*Ac"]),
            (SensorRole.SystemPower, [.. Prefixed(context.SystemPowerKey, ""), "smc/PSTR", "smc/PDTR"]),
            (SensorRole.MotherboardTemperature, [.. Intel("smc/Tm0P")]),
        ];
    }

    /// <summary>The role of every sensor that gets one (sensor key → role); <paramref name="keys"/> in catalog order (wildcards take the first).</summary>
    public static Dictionary<string, SensorRole> Assign(IReadOnlyList<string> keys, MacRoleContext context)
    {
        var roles = new Dictionary<string, SensorRole>(StringComparer.Ordinal);
        foreach (var (role, candidates) in Candidates(context))
        {
            if (FirstMatch(candidates, keys, roles) is { } key)
            {
                roles[key] = role;
            }
        }

        return roles;
    }

    /// <summary>Whether <paramref name="key"/> fits <paramref name="candidate"/>: equal, or with one '*' standing for any text.</summary>
    public static bool Matches(string candidate, string key)
    {
        var star = candidate.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
        {
            return string.Equals(candidate, key, StringComparison.Ordinal);
        }

        var prefix = candidate[..star];
        var suffix = candidate[(star + 1)..];
        return key.Length >= prefix.Length + suffix.Length && key.StartsWith(prefix, StringComparison.Ordinal)
            && key.EndsWith(suffix, StringComparison.Ordinal);
    }

    /// <summary>
    /// The SMC key of the system power from the values at discovery: PSTR (the whole system); on a Mac without a battery PSTR can read 0 (Mac
    /// Studio) – then PDTR (DC in), then PD0R (only without a battery: on a laptop it includes the charging). Null when none exists.
    /// </summary>
    public static string? SystemPowerKey(IReadOnlyDictionary<string, double> readings, bool hasBattery)
    {
        double? Reading(string key) => readings.TryGetValue(key, out var value) ? value : null;

        if (Reading("PSTR") is { } total && (total > 0 || hasBattery))
        {
            return "smc/PSTR";
        }

        if (Reading("PDTR") is > 0)
        {
            return "smc/PDTR";
        }

        if (!hasBattery && Reading("PD0R") is > 0)
        {
            return "smc/PD0R";
        }

        return readings.ContainsKey("PSTR") ? "smc/PSTR" : readings.ContainsKey("PDTR") ? "smc/PDTR" : null;
    }

    private static string[] Prefixed(string? key, string suffix) => key is null ? [] : [key + suffix];

    /// <summary>The first sensor without a role that fits a candidate, candidates in their order.</summary>
    private static string? FirstMatch(string[] candidates, IReadOnlyList<string> keys, Dictionary<string, SensorRole> taken)
    {
        foreach (var candidate in candidates)
        {
            var key = keys.FirstOrDefault(sensorKey => !taken.ContainsKey(sensorKey) && Matches(candidate, sensorKey));
            if (key is not null)
            {
                return key;
            }
        }

        return null;
    }
}
