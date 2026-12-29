using System.Globalization;
using System.Runtime.InteropServices;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo;

/// <summary>What a Linux computer is: the files of the kernel and /etc/os-release, without rights.</summary>
internal static class LinuxSystemInfo
{
    public static SystemSummary Read()
    {
        var release = Lines("/etc/os-release").Select(line => line.Split('=', 2)).Where(parts => parts.Length == 2).ToDictionary(parts => parts[0], parts => parts[1].Trim('"'));
        var cpu = Lines("/proc/cpuinfo").Select(line => line.Split(':', 2, StringSplitOptions.TrimEntries)).Where(parts => parts.Length == 2).ToLookup(parts => parts[0], parts => parts[1]);
        var memory = Lines("/proc/meminfo").FirstOrDefault(line => line.StartsWith("MemTotal:", StringComparison.Ordinal))?.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
        const string board = "/sys/class/dmi/id/", core = "/sys/devices/system/cpu/cpu0/";
        return new SystemSummary
        {
            Os = new OsSummary(release.GetValueOrDefault("NAME", "Linux"), release.GetValueOrDefault("VERSION_ID"), "Kernel " + Text("/proc/sys/kernel/osrelease"), RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), null,
                TimeSpan.FromMilliseconds(Environment.TickCount64)),
            Computer = new ComputerSummary(AppInfo.MachineName, Known(board + "product_name"), Known(board + "sys_vendor")),
            Cpu = new CpuSummary
            {
                Name = cpu["model name"].FirstOrDefault() ?? "",
                Vendor = cpu["vendor_id"].FirstOrDefault() switch { "GenuineIntel" => "Intel", "AuthenticAMD" => "AMD", var other => other },
                Cores = int.TryParse(cpu["cpu cores"].FirstOrDefault(), out var cores) ? cores * Math.Max(1, cpu["physical id"].Distinct().Count()) : null,
                Threads = Environment.ProcessorCount,
                Packages = cpu["physical id"].Distinct().Count() is > 0 and var packages ? packages : null,
                BaseClockMhz = Number(core + "cpufreq/base_frequency") / 1000,
                MaxClockMhz = Number(core + "cpufreq/cpuinfo_max_freq") / 1000,
                L2CacheKb = Cache(core + "cache/index2/size"),
                L3CacheKb = Cache(core + "cache/index3/size"),
            },
            Gpus = Cards(),
            Memory = double.TryParse(memory, CultureInfo.InvariantCulture, out var kilobytes) ? new MemorySummary { TotalBytes = (long)kilobytes * 1024 } : null,
            Motherboard = Known(board + "board_name") is { } product ? new MotherboardSummary(Known(board + "board_vendor"), product, Known(board + "bios_vendor"), Known(board + "bios_version"),
                DateTimeOffset.TryParseExact(Text(board + "bios_date"), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null) : null,
            Drives = [.. Folders("/sys/block").Where(disk => Directory.Exists(disk + "/device") && Number(disk + "/size") > 0).Select(disk =>
            {
                var name = Path.GetFileName(disk);
                var isNvme = name.StartsWith("nvme", StringComparison.Ordinal);
                return new DriveSummary(Known(disk + "/device/model") ?? name, (long)Number(disk + "/size")!.Value * 512, isNvme ? "NVMe" : null, isNvme ? DriveKind.Nvme : Text(disk + "/queue/rotational") switch { "1" => DriveKind.Hdd, "0" => DriveKind.Ssd, _ => DriveKind.Unknown });
            })],
            NetworkAdapters = [.. Folders("/sys/class/net").Where(adapter => Directory.Exists(adapter + "/device")).Select(adapter => new NetworkAdapterSummary(Path.GetFileName(adapter),
                Directory.Exists(adapter + "/wireless") ? NetworkKind.WiFi : NetworkKind.Ethernet, Number(adapter + "/speed") is > 0 and var speed ? (long)speed * 1_000_000 : null))],
            Battery = Folders("/sys/class/power_supply").Where(supply => Text(supply + "/type") == "Battery" && Text(supply + "/scope") != "Device").Select(battery => new BatterySummary(Number(battery + "/energy_full_design") / 1000,
                Number(battery + "/energy_full") / 1000, (int?)Number(battery + "/cycle_count"), Known(battery + "/technology"))).FirstOrDefault(),
        };
    }

    /// <summary>The cards by the list of names every system with pciutils has; without it only their maker.</summary>
    private static List<GpuSummary> Cards()
    {
        var cards = new List<GpuSummary>();
        foreach (var device in Folders("/sys/bus/pci/devices").Where(device => Text(device + "/class").StartsWith("0x03", StringComparison.Ordinal)))
        {
            var (vendor, model) = (Text(device + "/vendor").Replace("0x", ""), Text(device + "/device").Replace("0x", ""));
            var maker = vendor switch { "10de" => "NVIDIA", "1002" => "AMD", "8086" => "Intel", _ => null };
            var names = new[] { "/usr/share/misc/pci.ids", "/usr/share/hwdata/pci.ids" }.FirstOrDefault(File.Exists) is { } list
                ? File.ReadLines(list).SkipWhile(line => !line.StartsWith(vendor + "  ", StringComparison.Ordinal)).Skip(1).TakeWhile(line => line.StartsWith('\t') || line.StartsWith('#')) : [];
            var name = names.FirstOrDefault(line => line.StartsWith($"\t{model}  ", StringComparison.Ordinal))?[7..];
            cards.Add(new GpuSummary(name is not null ? $"{maker} {name}".Trim() : maker ?? T("Grafikkarte", "Graphics card"), maker, Number(device + "/mem_info_vram_total") is { } bytes ? (long)bytes : null, Known(device + "/driver/module/version")));
        }

        return cards;
    }

    /// <summary>What makers leave in the board when they have nothing to say is no name.</summary>
    private static string? Known(string file) => Text(file) is { Length: > 0 } text && !text.Contains("O.E.M.", StringComparison.OrdinalIgnoreCase) && !text.Equals("Default string", StringComparison.OrdinalIgnoreCase)
        && !text.StartsWith("System ", StringComparison.Ordinal) ? text : null;

    private static int? Cache(string file) => Text(file) is { Length: > 1 } text && int.TryParse(text[..^1], out var size) ? text[^1] == 'M' ? size * 1024 : size : null;

    private static double? Number(string file) => double.TryParse(Text(file), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string Text(string file) => string.Join('\n', Lines(file)).Trim();

    private static string[] Lines(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllLines(file) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string[] Folders(string folder) => Directory.Exists(folder) ? [.. Directory.GetFileSystemEntries(folder).Order(StringComparer.Ordinal)] : [];
}
