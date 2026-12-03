using System.Runtime.InteropServices;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// What the computer is made of (<see cref="SystemSummary"/>, the page "System" and the status of this computer in the cloud), read once and kept
/// (<see cref="Refresh"/> reads again). Still in work: the full readers (Windows: WMI + LibreHardwareMonitor's names; macOS: sysctl +
/// system_profiler -json) come next; until then the summary holds what .NET tells (system, computer name, processor count, memory).
/// The demo and the tests set a fixed summary (<see cref="UseSummary"/>).
/// </summary>
public static class SystemInfoService
{
    private static readonly object Gate = new();
    private static SystemSummary? _cached;
    private static SystemSummary? _fixed;

    /// <summary>The summary (read on the first call, then kept).</summary>
    public static SystemSummary Get()
    {
        if (_fixed is { } summary)
        {
            return summary;
        }

        lock (Gate)
        {
            return _cached ??= Read();
        }
    }

    /// <summary>Reads the summary again (a drive or screen was added) and returns it.</summary>
    public static SystemSummary Refresh()
    {
        lock (Gate)
        {
            _cached = null;
        }

        return Get();
    }

    /// <summary>A plain-text report of the summary ("Bericht kopieren / speichern"), German, one line per value.</summary>
    public static string Report(SystemSummary summary)
    {
        var lines = new List<string> { $"ThixSense {AppInfo.Version} – Systembericht {AppClock.Now:dd.MM.yyyy HH:mm}", "" };
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add($"{label}: {value}");
            }
        }

        Add("Computer", summary.Computer?.Name);
        Add("Modell", string.Join(" ", new[] { summary.Computer?.Manufacturer, summary.Computer?.Model }.Where(part => !string.IsNullOrEmpty(part))));
        Add("Betriebssystem", summary.Os is { } os ? string.Join(" ", new[] { os.Name, os.Version, os.Build is null ? null : $"(Build {os.Build})", os.Architecture }.Where(part => part is not null)) : null);
        if (summary.Cpu is { } cpu)
        {
            Add("Prozessor", cpu.Name);
            Add("Kerne / Threads", cpu.Cores is null ? null : $"{cpu.Cores} / {cpu.Threads ?? cpu.Cores}");
            Add("Takt", cpu.MaxClockMhz is null ? null : $"{SensorFormat.Value(SensorKind.Clock, cpu.BaseClockMhz ?? cpu.MaxClockMhz.Value)} – {SensorFormat.Value(SensorKind.Clock, cpu.MaxClockMhz.Value)}");
            Add("Sockel", cpu.Socket);
        }

        foreach (var gpu in summary.Gpus)
        {
            Add("Grafik", gpu.MemoryBytes is { } memory ? $"{gpu.Name} ({SensorFormat.Value(SensorKind.Data, memory / 1024d / 1024 / 1024)})" : gpu.Name);
        }

        if (summary.Memory is { } ram)
        {
            Add("Arbeitsspeicher", $"{SensorFormat.Value(SensorKind.Data, ram.TotalBytes / 1024d / 1024 / 1024)}{(ram.Type is null ? "" : " " + ram.Type)}");
        }

        if (summary.Motherboard is { } board)
        {
            Add("Mainboard", string.Join(" ", new[] { board.Manufacturer, board.Product }.Where(part => !string.IsNullOrEmpty(part))));
            Add("BIOS", string.Join(" ", new[] { board.BiosVendor, board.BiosVersion }.Where(part => !string.IsNullOrEmpty(part))));
        }

        foreach (var drive in summary.Drives)
        {
            Add("Laufwerk", $"{drive.Model} ({SensorFormat.Value(SensorKind.Data, drive.SizeBytes / 1024d / 1024 / 1024)}{(drive.Interface is null ? "" : ", " + drive.Interface)})");
        }

        foreach (var display in summary.Displays)
        {
            Add("Bildschirm", display.Width is null ? display.Name : $"{display.Name} ({display.Width} × {display.Height}{(display.RefreshHz is null ? "" : $", {display.RefreshHz:0} Hz")})");
        }

        foreach (var adapter in summary.NetworkAdapters)
        {
            Add("Netzwerk", adapter.Name);
        }

        if (summary.Battery is { } battery)
        {
            Add("Akku", battery.HealthPercent is { } health ? $"{health.ToString("0", SensorFormat.German)} % Kapazität, {battery.Cycles} Ladezyklen" : battery.Chemistry);
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>A fixed summary instead of reading the system (the demo computer, tests, snapshots); null = read the system again.</summary>
    public static void UseSummary(SystemSummary? summary)
    {
        _fixed = summary;
        lock (Gate)
        {
            _cached = null;
        }
    }

    /// <summary>The platform reader (Windows: <see cref="SystemInfo.WindowsSystemInfo"/>, macOS: <see cref="SystemInfo.MacSystemInfo"/>), else the basic summary.</summary>
    private static SystemSummary Read()
    {
        SystemSummary? platform = null;
        try
        {
            platform = OperatingSystem.IsWindows() ? SystemInfo.WindowsSystemInfo.Read()
                : OperatingSystem.IsMacOS() ? SystemInfo.MacSystemInfo.Read()
                : null;
        }
        catch (Exception exception)
        {
            Log.Warning($"System summary: the platform reader failed ({exception.GetType().Name}: {exception.Message})");
        }

        return platform ?? ReadBasic();
    }

    /// <summary>What .NET tells without asking the system's own interfaces.</summary>
    private static SystemSummary ReadBasic()
    {
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return new SystemSummary
        {
            Os = new OsSummary(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : RuntimeInformation.OSDescription,
                Environment.OSVersion.Version.ToString(), null, RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), null,
                TimeSpan.FromMilliseconds(Environment.TickCount64)),
            Computer = new ComputerSummary(AppInfo.MachineName),
            Cpu = new CpuSummary { Name = ProcessorName() ?? "", Threads = Environment.ProcessorCount },
            Memory = memory > 0 ? new MemorySummary { TotalBytes = memory } : null,
        };
    }

    /// <summary>The name of the processor (Windows: the registry, macOS: sysctl); null when it cannot be read.</summary>
    private static string? ProcessorName()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return ReadWindowsProcessorName();
            }

            if (OperatingSystem.IsMacOS())
            {
                var result = ProcessRunner.Run("/usr/sbin/sysctl", ["-n", "machdep.cpu.brand_string"], TimeSpan.FromSeconds(5));
                return result.Succeeded ? result.Output.Trim() : null;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                              or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"The processor name could not be read: {exception.Message}");
        }

        return null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? ReadWindowsProcessorName()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim();
    }
}
