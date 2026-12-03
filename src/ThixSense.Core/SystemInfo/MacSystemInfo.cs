using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.SystemInfo.Mac;

namespace ThixSense.Core.SystemInfo;

/// <summary>
/// The system summary of macOS: sysctl and the IORegistry (chip, cores per cluster, memory, caches, macOS version and build, boot time, battery)
/// plus <c>system_profiler -json</c> (model, graphics with cores, screens, memory slots, NVMe and SATA drives, network services, battery cycles)
/// through <see cref="ProcessRunner"/> with a timeout. It takes a few seconds: SystemInfoService calls it once and keeps the result. Nothing that
/// identifies the Mac (serial number, UUID, MAC address) is in the summary.
/// </summary>
[SupportedOSPlatform("macos")]
public static class MacSystemInfo
{
    /// <summary>The summary; without system_profiler (it failed or took too long) only what sysctl tells.</summary>
    public static SystemSummary? Read()
    {
        var facts = MacSystemFactsReader.Read();
        var profile = SystemProfiler.ReadProfile();
        return MacSummaryBuilder.Build(facts, profile, AppInfo.MachineName, DateTimeOffset.UtcNow);
    }
}
