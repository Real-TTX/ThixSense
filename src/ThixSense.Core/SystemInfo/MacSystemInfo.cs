using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo;

/// <summary>The system summary of macOS (sysctl + system_profiler -json). Placeholder: null = only the basic summary.</summary>
[SupportedOSPlatform("macos")]
public static class MacSystemInfo
{
    public static SystemSummary? Read() => null;
}
