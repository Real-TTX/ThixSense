using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.SystemInfo.Mac;

/// <summary>
/// Runs <c>/usr/sbin/system_profiler -json …</c> through <see cref="ProcessRunner"/> (no rights, no privacy prompt for these data types). It takes
/// about 1–5 s (SPDisplays and SPNetwork are the slow ones), longer in a VM: never on the UI thread, always with a timeout. The summary is kept by
/// SystemInfoService; the network services of the last run are kept here for the names of the network sensors.
/// </summary>
internal static class SystemProfiler
{
    public const string Program = "/usr/sbin/system_profiler";

    /// <summary>What the system summary reads.</summary>
    public static readonly string[] SummaryDataTypes =
    [
        "SPHardwareDataType", "SPDisplaysDataType", "SPMemoryDataType", "SPNVMeDataType", "SPSerialATADataType", "SPPowerDataType", "SPNetworkDataType",
    ];

    public static readonly TimeSpan SummaryTimeout = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(20);

    private static volatile IReadOnlyList<MacNetworkService>? _lastNetworkServices;

    /// <summary>The network services of the last run that read them (null = none yet).</summary>
    public static IReadOnlyList<MacNetworkService>? LastNetworkServices => _lastNetworkServices;

    /// <summary>Everything the summary needs, or null when system_profiler failed or took too long.</summary>
    public static MacProfile? ReadProfile()
    {
        var profile = SystemProfilerParser.TryParse(Run(SummaryDataTypes, SummaryTimeout));
        if (profile is not null)
        {
            _lastNetworkServices = profile.Network;
        }

        return profile;
    }

    /// <summary>Only the network services (the names "WLAN (en0)" and the primary interface), or null.</summary>
    public static IReadOnlyList<MacNetworkService>? ReadNetworkServices()
    {
        var services = SystemProfilerParser.TryParse(Run(["SPNetworkDataType"], NetworkTimeout))?.Network;
        if (services is not null)
        {
            _lastNetworkServices = services;
        }

        return services;
    }

    /// <summary>The JSON system_profiler printed, or null.</summary>
    private static string? Run(IReadOnlyList<string> dataTypes, TimeSpan timeout)
    {
        try
        {
            var result = ProcessRunner.Run(Program, ["-json", .. dataTypes], timeout);
            if (result.Succeeded && result.Output.TrimStart().StartsWith('{'))
            {
                return result.Output;
            }

            Log.Warning($"system_profiler {string.Join(' ', dataTypes)} gave no JSON (exit code {result.ExitCode})");
            return null;
        }
        catch (OperationCanceledException)
        {
            Log.Warning($"system_profiler {string.Join(' ', dataTypes)} took longer than {timeout.TotalSeconds:0} s");
            return null;
        }
    }
}
