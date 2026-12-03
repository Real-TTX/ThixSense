using System.Runtime.Versioning;
using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo;

/// <summary>The system summary of Windows (SMBIOS, registry, IOCTLs, display and network APIs). Placeholder: null = only the basic summary.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsSystemInfo
{
    public static SystemSummary? Read() => null;
}
