using System.Runtime.InteropServices;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// What the computer is made of (<see cref="SystemSummary"/>, the page "System" and the status of this computer in the cloud), read once and kept
/// (<see cref="Refresh"/> reads again). The readers take time (macOS: system_profiler, seconds; Windows: SMBIOS, SetupAPI, drive IOCTLs), so the UI
/// never waits for them: the app reads at its start in the background (<see cref="GetAsync"/>), the pages ask <see cref="TryGet"/> and show the
/// summary when <see cref="Changed"/> says it is there. The uptime is kept as the boot time: every summary handed out tells the uptime of now.
/// The demo and the tests set a fixed summary (<see cref="UseSummary"/>).
/// </summary>
public static class SystemInfoService
{
    /// <summary>One read at a time; readers of the kept summary never wait for it.</summary>
    private static readonly object ReadGate = new();
    private static volatile SystemSummary? _cached;
    private static volatile SystemSummary? _fixed;

    /// <summary>Grows with every <see cref="UseSummary"/>: a read that began before is handed out but not kept.</summary>
    private static int _generation;

    /// <summary>The generation a background read of <see cref="TryGet"/> runs for (-1: none runs).</summary>
    private static int _backgroundGeneration = -1;

    /// <summary>The summary was read (the first time or again) or set; on the thread that read it – the UI posts.</summary>
    public static event EventHandler<SystemSummary>? Changed;

    /// <summary>Tests: what the platform reader returns instead (a slow one shows that the UI does not wait).</summary>
    internal static Func<SystemSummary>? ReaderForTests { get; set; }

    /// <summary>The summary – read on the first call (it blocks for as long as the reader takes: never call it on the UI thread before it is there).</summary>
    public static SystemSummary Get() => Kept() ?? ReadOnce();

    /// <summary>
    /// The summary when it is there, without waiting: null while it is read – then the reading starts in the background (when it is not running
    /// yet) and <see cref="Changed"/> comes when it is done. For the UI thread.
    /// </summary>
    public static SystemSummary? TryGet()
    {
        if (Kept() is { } summary)
        {
            return summary;
        }

        var generation = Volatile.Read(ref _generation);
        if (Interlocked.Exchange(ref _backgroundGeneration, generation) != generation)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    ReadOnce();
                }
                finally
                {
                    Interlocked.CompareExchange(ref _backgroundGeneration, -1, generation);
                }
            });
        }

        return null;
    }

    /// <summary>The summary, read in the background when it is not there yet (the app's start; the UI awaits it).</summary>
    public static Task<SystemSummary> GetAsync() => Kept() is { } summary ? Task.FromResult(summary) : Task.Run(ReadOnce);

    /// <summary>
    /// Reads the summary again (a drive or screen was added) and returns it. Until the new one is there, <see cref="TryGet"/> and <see cref="Get"/>
    /// return the one before (they never wait for this read).
    /// </summary>
    public static SystemSummary Refresh()
    {
        if (_fixed is { } summary)
        {
            return summary;
        }

        SystemSummary read;
        bool kept;
        lock (ReadGate)
        {
            (read, kept) = ReadAndKeep();
        }

        if (kept)
        {
            Changed?.Invoke(null, read);
        }

        return WithUptimeOfNow(read);
    }

    /// <summary>A plain-text report of the summary ("Bericht kopieren / speichern") in the language in force, one line per value.</summary>
    public static string Report(SystemSummary summary)
    {
        var lines = new List<string> { F("ThixSense {0} – Systembericht {1}", "ThixSense {0} – System report {1}", AppInfo.Version, AppClock.Now.ToString("g", SensorFormat.Culture)), "" };
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add($"{label}: {value}");
            }
        }

        Add("Computer", summary.Computer?.Name);
        Add(T("Modell", "Model"), string.Join(" ", new[] { summary.Computer?.Manufacturer, summary.Computer?.Model }.Where(part => !string.IsNullOrEmpty(part))));
        Add(T("Betriebssystem", "Operating system"), summary.Os is { } os ? string.Join(" ", new[] { os.Name, os.Version, os.Build is null ? null : $"(Build {os.Build})", os.Architecture }.Where(part => part is not null)) : null);
        if (summary.Cpu is { } cpu)
        {
            Add(T("Prozessor", "Processor"), cpu.Name);
            Add(T("Kerne / Threads", "Cores / threads"), cpu.Cores is null ? null : $"{cpu.Cores} / {cpu.Threads ?? cpu.Cores}");
            Add(T("Takt", "Clock"), cpu.MaxClockMhz is null ? null : $"{SensorFormat.Value(SensorKind.Clock, cpu.BaseClockMhz ?? cpu.MaxClockMhz.Value)} – {SensorFormat.Value(SensorKind.Clock, cpu.MaxClockMhz.Value)}");
            Add(T("Sockel", "Socket"), cpu.Socket);
        }

        foreach (var gpu in summary.Gpus)
        {
            Add(T("Grafik", "Graphics"), gpu.MemoryBytes is { } memory ? $"{gpu.Name} ({SensorFormat.Value(SensorKind.Data, memory / 1024d / 1024 / 1024)})" : gpu.Name);
        }

        if (summary.Memory is { } ram)
        {
            Add(T("Arbeitsspeicher", "Memory"), $"{SensorFormat.Value(SensorKind.Data, ram.TotalBytes / 1024d / 1024 / 1024)}{(ram.Type is null ? "" : " " + ram.Type)}");
            foreach (var module in ram.Modules)
            {
                Add(F("Modul {0}", "Module {0}", string.Join(" / ", new[] { module.Bank, module.Slot }.Where(part => !string.IsNullOrEmpty(part)))).TrimEnd(),
                    string.Join(", ", new[]
                    {
                        SensorFormat.Value(SensorKind.Data, module.SizeBytes / 1024d / 1024 / 1024), module.Type, module.FormFactor,
                        module.SpeedMts is null ? null : $"{module.SpeedMts} MT/s", module.Ranks is { } ranks ? RanksText(ranks) : null,
                        module.IsEcc is true ? "ECC" : null, module.Manufacturer, module.PartNumber,
                    }.Where(part => !string.IsNullOrEmpty(part))));
            }
        }

        if (summary.Motherboard is { } board)
        {
            Add(T("Mainboard", "Motherboard"), string.Join(" ", new[] { board.Manufacturer, board.Product }.Where(part => !string.IsNullOrEmpty(part))));
            Add("BIOS", string.Join(" ", new[] { board.BiosVendor, board.BiosVersion }.Where(part => !string.IsNullOrEmpty(part))));
        }

        foreach (var drive in summary.Drives)
        {
            Add(T("Laufwerk", "Drive"), $"{drive.Model} ({SensorFormat.Value(SensorKind.Data, drive.SizeBytes / 1024d / 1024 / 1024)}{(drive.Interface is null ? "" : ", " + drive.Interface)})");
        }

        foreach (var display in summary.Displays)
        {
            Add(T("Bildschirm", "Display"), display.Width is null ? display.Name : $"{display.Name} ({display.Width} × {display.Height}{(display.RefreshHz is null ? "" : $", {display.RefreshHz:0} Hz")})");
        }

        foreach (var adapter in summary.NetworkAdapters)
        {
            Add(T("Netzwerk", "Network"), adapter.Name);
        }

        if (summary.Battery is { } battery)
        {
            Add(T("Akku", "Battery"), battery.HealthPercent is { } health
                ? F("{0} % Kapazität, {1} Ladezyklen", "{0} % capacity, {1} charge cycles", health.ToString("0", SensorFormat.Culture), battery.Cycles)
                : battery.Chemistry);
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>The ranks of a memory module: "1 (Single Rank)", "2 (Dual Rank)" – the technical names in both languages.</summary>
    public static string RanksText(int ranks) => ranks switch
    {
        1 => "1 (Single Rank)",
        2 => "2 (Dual Rank)",
        4 => "4 (Quad Rank)",
        8 => "8 (Octal Rank)",
        _ => ranks.ToString(SensorFormat.Culture),
    };

    /// <summary>A fixed summary instead of reading the system (the demo computer, tests, snapshots); null = read the system again.</summary>
    public static void UseSummary(SystemSummary? summary)
    {
        Interlocked.Increment(ref _generation);
        _fixed = summary;
        _cached = null;
        if (summary is not null)
        {
            Changed?.Invoke(null, summary);
        }
    }

    /// <summary>The fixed or the kept summary (with the uptime of now), or null before the first read.</summary>
    private static SystemSummary? Kept() => _fixed ?? (_cached is { } cached ? WithUptimeOfNow(cached) : null);

    /// <summary>Reads the summary unless another caller read it meanwhile (one read at a time), keeps it and says so.</summary>
    private static SystemSummary ReadOnce()
    {
        SystemSummary read;
        bool kept;
        lock (ReadGate)
        {
            if (Kept() is { } done)
            {
                return done;
            }

            (read, kept) = ReadAndKeep();
        }

        if (kept)
        {
            Changed?.Invoke(null, read);
        }

        return WithUptimeOfNow(read);
    }

    /// <summary>Reads (under <see cref="ReadGate"/>) and keeps the result – unless <see cref="UseSummary"/> came meanwhile.</summary>
    private static (SystemSummary Read, bool Kept) ReadAndKeep()
    {
        var generation = Volatile.Read(ref _generation);
        var read = Read();
        if (generation != Volatile.Read(ref _generation))
        {
            return (read, false);
        }

        _cached = read;
        return (read, true);
    }

    /// <summary>The summary with the uptime of now (from the boot time; a summary without one stays as it is).</summary>
    private static SystemSummary WithUptimeOfNow(SystemSummary summary) =>
        summary.Os is { BootTime: not null } os ? summary with { Os = os with { Uptime = os.UptimeAt(AppClock.UtcNow) } } : summary;

    /// <summary>
    /// The platform reader (Windows: <see cref="SystemInfo.WindowsSystemInfo"/>, macOS: <see cref="SystemInfo.MacSystemInfo"/>), else the basic summary;
    /// the uptime the reader saw becomes the boot time (whole seconds).
    /// </summary>
    private static SystemSummary Read()
    {
        SystemSummary? platform = null;
        try
        {
            platform = ReaderForTests is { } reader ? reader()
                : OperatingSystem.IsWindows() ? SystemInfo.WindowsSystemInfo.Read()
                : OperatingSystem.IsMacOS() ? SystemInfo.MacSystemInfo.Read()
                : OperatingSystem.IsLinux() ? SystemInfo.LinuxSystemInfo.Read()
                : null;
        }
        catch (Exception exception)
        {
            Log.Warning($"System summary: the platform reader failed ({exception.GetType().Name}: {exception.Message})");
        }

        var summary = platform ?? ReadBasic();
        if (summary.Os is not { BootTime: null, Uptime: { } uptime } os)
        {
            return summary;
        }

        var boot = AppClock.UtcNow - uptime;
        return summary with { Os = os with { BootTime = boot.AddTicks(-(boot.UtcTicks % TimeSpan.TicksPerSecond)) } };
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
