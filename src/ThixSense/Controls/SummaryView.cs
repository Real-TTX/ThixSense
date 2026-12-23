using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Controls;

/// <summary>
/// What a computer is made of (<see cref="SystemSummary"/>, HWiNFO's "Summary") in tabs: Übersicht | Prozessor | Grafik | Speicher | Mainboard |
/// Laufwerke | Netzwerk | Betriebssystem | Akku – only the tabs that have data. Each tab is a column of cards with the facts (MatFacts), one card per
/// graphics card, module, drive or adapter. The page System shows this computer, the device detail another one – the same control.
/// </summary>
public sealed class SummaryView : UserControl
{
    public static string OverviewTab => T("Übersicht", "Overview");
    public static string CpuTab => T("Prozessor", "Processor");
    public static string GraphicsTab => T("Grafik", "Graphics");
    public static string MemoryTab => T("Speicher", "Memory");
    public static string BoardTab => T("Mainboard", "Motherboard");
    public static string DrivesTab => T("Laufwerke", "Drives");
    public static string NetworkTab => T("Netzwerk", "Network");
    public static string OsTab => T("Betriebssystem", "Operating system");
    public static string BatteryTab => T("Akku", "Battery");

    private readonly TabControl _tabs = new();

    public SummaryView()
    {
        Content = _tabs;
    }

    public TabControl Tabs => _tabs;

    /// <summary>The headers of the tabs shown.</summary>
    public IReadOnlyList<string> TabNames => _tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string ?? "").ToList();

    /// <summary>
    /// Shows a summary (the tab chosen before stays chosen when it is still there): this computer's with the uptime of now; another computer's
    /// (<paramref name="sharedAt"/>: when it shared it) with its uptime at that moment, marked "Stand …".
    /// </summary>
    public void Show(SystemSummary summary, DateTimeOffset? sharedAt = null)
    {
        var chosen = (_tabs.SelectedItem as TabItem)?.Header as string;
        var uptime = UptimeText(summary.Os, sharedAt);
        var tabs = new List<TabItem>();

        // a tab: its first card across the width (the facts of the whole), the cards of its parts (modules, drives …) as tiles beside each other
        void Add(string header, IReadOnlyList<Control> lead, IReadOnlyList<Control>? parts = null)
        {
            if (lead.Count == 0 && parts is not { Count: > 0 })
            {
                return;
            }

            var column = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 8) };
            column.Children.AddRange(lead);
            if (parts is { Count: > 0 })
            {
                var tiles = new TilePanel { MinTileWidth = 340, Spacing = 14 };
                tiles.Children.AddRange(parts);
                column.Children.Add(tiles);
            }

            // as wide as the page up to a readable width, at the left
            var width = new Grid { ColumnDefinitions = [new ColumnDefinition(1, GridUnitType.Star) { MaxWidth = 960 }, new ColumnDefinition(0, GridUnitType.Auto)] };
            width.Children.Add(column);
            tabs.Add(PageLayout.Tab(header, width));
        }

        Add(OverviewTab, Card(null, null, Overview(summary, uptime)));
        Add(CpuTab, summary.Cpu is { } cpu ? Card(null, null, Cpu(cpu)) : []);
        Add(GraphicsTab, [], [.. summary.Gpus.SelectMany(gpu => Card(gpu.Name, "monitor", Gpu(gpu))), .. Displays(summary)]);
        Add(MemoryTab, summary.Memory is { } memory ? Card(null, null, MemoryFacts(memory)) : [], summary.Memory is { } modules ? MemoryModules(modules) : []);
        Add(BoardTab, summary.Motherboard is { } board ? Card(null, null, Board(board)) : []);
        Add(DrivesTab, [], summary.Drives.SelectMany(drive => Card(drive.Model, "hard-drive", Drive(drive))).ToList());
        Add(NetworkTab, [], summary.NetworkAdapters.SelectMany(adapter => Card(adapter.Name, "network", Adapter(adapter))).ToList());
        Add(OsTab, summary.Os is { } os ? Card(null, null, Os(os, uptime)) : []);
        Add(BatteryTab, summary.Battery is { } battery ? Card(null, null, Battery(battery)) : []);

        _tabs.ItemsSource = tabs;
        _tabs.SelectedItem = tabs.FirstOrDefault(tab => tab.Header as string == chosen) ?? tabs.FirstOrDefault();
    }

    /// <summary>Selects a tab by its header (tests, snapshots).</summary>
    public void SelectTab(string header) => _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Header as string == header) ?? _tabs.SelectedItem;

    /// <summary>The facts of a tab (all of its cards), for tests.</summary>
    public IReadOnlyList<MatFact> FactsOf(string header) =>
        _tabs.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Header as string == header) is { Content: ScrollViewer { Content: Grid { Children: [StackPanel column, ..] } } }
            ? column.Children.OfType<Border>().Concat(column.Children.OfType<TilePanel>().SelectMany(tiles => tiles.Children.OfType<Border>()))
                .Select(card => card.Child).OfType<StackPanel>().SelectMany(stack => stack.Children.OfType<MatFacts>())
                .SelectMany(facts => facts.Facts).ToList()
            : [];

    // ---- The facts ----------------------------------------------------------------------------------------------------------

    private static List<MatFact> Overview(SystemSummary summary, string? uptime)
    {
        var facts = new List<MatFact>();
        Add(facts, "Computer", summary.Computer?.Name);
        Add(facts, T("Modell", "Model"), Join(" ", summary.Computer?.Manufacturer, summary.Computer?.Model));
        Add(facts, T("Betriebssystem", "Operating system"), summary.Os is { } os ? Join(" ", os.Name, os.Version) : null);
        Add(facts, T("Prozessor", "Processor"), summary.Cpu?.Name);
        Add(facts, T("Grafik", "Graphics"), summary.Gpus.Count > 0 ? string.Join(", ", summary.Gpus.Select(gpu => gpu.Name)) : null);
        Add(facts, T("Arbeitsspeicher", "Memory"), summary.Memory is { TotalBytes: > 0 } memory ? Join(" ", Ui.FormatSize(memory.TotalBytes), memory.Type) : null);
        Add(facts, T("Mainboard", "Motherboard"), summary.Motherboard is { } board ? Join(" ", board.Manufacturer, board.Product) : null);
        Add(facts, T("Laufwerke", "Drives"), summary.Drives.Count > 0 ? string.Join(", ", summary.Drives.Select(drive => $"{drive.Model} ({Ui.FormatSize(drive.SizeBytes)})")) : null);
        Add(facts, T("Bildschirme", "Displays"), summary.Displays.Count > 0 ? string.Join(", ", summary.Displays.Select(DisplayText)) : null);
        Add(facts, T("Akku", "Battery"), summary.Battery is { HealthPercent: { } health } ? HealthText(health) : summary.Battery is not null ? T("vorhanden", "present") : null);
        Add(facts, T("Läuft seit", "Running for"), uptime);
        return facts;
    }

    private static List<MatFact> Cpu(CpuSummary cpu)
    {
        var facts = new List<MatFact>();
        Add(facts, "Name", cpu.Name);
        Add(facts, T("Hersteller", "Manufacturer"), cpu.Vendor);
        Add(facts, T("Kerne", "Cores"), cpu.PerformanceCores is { } performance && cpu.EfficiencyCores is { } efficiency
            ? F("{0} ({1} Leistung, {2} Effizienz)", "{0} ({1} performance, {2} efficiency)", cpu.Cores ?? performance + efficiency, performance, efficiency)
            : cpu.Cores?.ToString(Culture));
        Add(facts, "Threads", cpu.Threads?.ToString(Culture));
        Add(facts, T("Prozessoren", "Processors"), cpu.Packages is > 1 ? cpu.Packages.Value.ToString(Culture) : null);
        Add(facts, T("Sockel", "Socket"), cpu.Socket);
        Add(facts, T("Basistakt", "Base clock"), cpu.BaseClockMhz is { } baseClock ? SensorFormat.Value(SensorKind.Clock, baseClock) : null);
        Add(facts, T("Höchster Takt", "Maximum clock"), cpu.MaxClockMhz is { } maxClock ? SensorFormat.Value(SensorKind.Clock, maxClock) : null);
        Add(facts, T("L1-Cache", "L1 cache"), Cache(cpu.L1CacheKb));
        Add(facts, T("L2-Cache", "L2 cache"), Cache(cpu.L2CacheKb));
        Add(facts, T("L3-Cache", "L3 cache"), Cache(cpu.L3CacheKb));
        Add(facts, T("Befehlssätze", "Instruction sets"), cpu.Features.Count > 0 ? string.Join(", ", cpu.Features) : null);
        return facts;
    }

    private static List<MatFact> Gpu(GpuSummary gpu)
    {
        var facts = new List<MatFact>();
        Add(facts, T("Hersteller", "Manufacturer"), gpu.Vendor);
        Add(facts, T("Grafikspeicher", "Graphics memory"), gpu.MemoryBytes is > 0 ? Ui.FormatSize(gpu.MemoryBytes.Value) : null);
        Add(facts, T("Treiber", "Driver"), gpu.DriverVersion, mono: true);
        Add(facts, T("Treiberdatum", "Driver date"), gpu.DriverDate?.ToString("d", Culture));
        return facts.Count > 0 ? facts : [new MatFact("Name", gpu.Name)];
    }

    private static List<Control> Displays(SystemSummary summary) =>
        summary.Displays.Count == 0 ? [] : Card(T("Bildschirme", "Displays"), "tv", summary.Displays.Select(display => new MatFact(display.Name, DisplayDetail(display))).ToList());

    private static List<MatFact> MemoryFacts(MemorySummary memory)
    {
        var facts = new List<MatFact>();
        Add(facts, T("Gesamt", "Total"), memory.TotalBytes > 0 ? Ui.FormatSize(memory.TotalBytes) : null);
        Add(facts, T("Art", "Type"), memory.Type);
        Add(facts, T("Module", "Modules"), memory.Modules.Count > 0 ? memory.Modules.Count.ToString(Culture) : null);
        Add(facts, T("Steckplätze", "Slots"), memory.Slots is { } slots && slots >= memory.Modules.Count
            ? F("{0} von {1} belegt", "{0} of {1} in use", memory.Modules.Count, slots)
            : null);
        Add(facts, T("Höchstens möglich", "Maximum supported"), memory.MaxBytes is > 0 ? Ui.FormatSize(memory.MaxBytes.Value) : null);
        return facts;
    }

    private static List<Control> MemoryModules(MemorySummary memory)
    {
        var cards = new List<Control>();
        foreach (var module in memory.Modules)
        {
            var moduleFacts = new List<MatFact>();
            Add(moduleFacts, T("Größe", "Size"), Ui.FormatSize(module.SizeBytes));
            Add(moduleFacts, T("Geschwindigkeit", "Speed"), module.SpeedMts is { } speed ? $"{speed.ToString("N0", Culture)} MT/s" : null);
            Add(moduleFacts, T("Nenngeschwindigkeit", "Rated speed"), module.RatedSpeedMts is { } rated && rated != module.SpeedMts ? $"{rated.ToString("N0", Culture)} MT/s" : null);
            Add(moduleFacts, T("Art", "Type"), module.Type);
            Add(moduleFacts, "Ranks", module.Ranks is { } ranks ? SystemInfoService.RanksText(ranks) : null);
            Add(moduleFacts, T("Bauform", "Form factor"), module.FormFactor);
            Add(moduleFacts, "ECC", module.IsEcc is { } ecc ? ecc ? T("Ja", "Yes") : T("Nein", "No") : null);
            Add(moduleFacts, T("Spannung", "Voltage"), module.Voltage is { } voltage ? $"{voltage.ToString("0.00#", Culture)} V" : null);
            Add(moduleFacts, T("Kanal", "Channel"), module.Bank);
            Add(moduleFacts, T("Hersteller", "Manufacturer"), module.Manufacturer);
            Add(moduleFacts, T("Teilenummer", "Part number"), module.PartNumber, mono: true);
            cards.AddRange(Card(module.Slot is { Length: > 0 } slot ? F("Steckplatz {0}", "Slot {0}", slot) : T("Modul", "Module"), "layers", moduleFacts));
        }

        return cards;
    }

    private static List<MatFact> Board(MotherboardSummary board)
    {
        var facts = new List<MatFact>();
        Add(facts, T("Hersteller", "Manufacturer"), board.Manufacturer);
        Add(facts, T("Modell", "Model"), board.Product);
        Add(facts, T("BIOS-Hersteller", "BIOS vendor"), board.BiosVendor);
        Add(facts, T("BIOS-Version", "BIOS version"), board.BiosVersion, mono: true);
        Add(facts, T("BIOS-Datum", "BIOS date"), board.BiosDate?.ToString("d", Culture));
        return facts;
    }

    private static List<MatFact> Drive(DriveSummary drive)
    {
        var facts = new List<MatFact>();
        Add(facts, T("Größe", "Size"), Ui.FormatSize(drive.SizeBytes));
        Add(facts, T("Schnittstelle", "Interface"), drive.Interface);
        Add(facts, T("Art", "Type"), drive.Kind switch
        {
            DriveKind.Nvme => T("NVMe-SSD", "NVMe SSD"),
            DriveKind.Ssd => "SSD",
            DriveKind.Hdd => T("Festplatte", "Hard disk"),
            _ => null,
        });
        return facts;
    }

    private static List<MatFact> Adapter(NetworkAdapterSummary adapter)
    {
        var facts = new List<MatFact>();
        Add(facts, T("Art", "Type"), adapter.Kind switch
        {
            NetworkKind.Ethernet => "Ethernet",
            NetworkKind.WiFi => T("WLAN", "Wi-Fi"),
            NetworkKind.Bluetooth => "Bluetooth",
            NetworkKind.Virtual => T("Virtuell", "Virtual"),
            _ => T("Andere", "Other"),
        });
        Add(facts, T("Geschwindigkeit", "Speed"), adapter.SpeedBitsPerSecond is > 0 ? Speed(adapter.SpeedBitsPerSecond.Value) : null);
        return facts;
    }

    private static List<MatFact> Os(OsSummary os, string? uptime)
    {
        var facts = new List<MatFact>();
        Add(facts, "Name", os.Name);
        Add(facts, "Version", os.Version);
        Add(facts, "Build", os.Build, mono: true);
        Add(facts, T("Architektur", "Architecture"), os.Architecture);
        Add(facts, T("Installiert am", "Installed on"), os.InstallDate?.ToLocalTime().ToString("d", Culture));
        Add(facts, T("Läuft seit", "Running for"), uptime);
        return facts;
    }

    private static List<MatFact> Battery(BatterySummary battery)
    {
        var facts = new List<MatFact>();
        Add(facts, T("Zustand", "Health"), battery.HealthPercent is { } health ? HealthText(health) : null);
        Add(facts, T("Ursprüngliche Kapazität", "Design capacity"), battery.DesignCapacityMwh is { } design ? $"{(design / 1000).ToString("0.0", Culture)} Wh" : null);
        Add(facts, T("Volle Ladung", "Full charge"), battery.FullChargeCapacityMwh is { } full ? $"{(full / 1000).ToString("0.0", Culture)} Wh" : null);
        Add(facts, T("Ladezyklen", "Charge cycles"), battery.Cycles?.ToString("N0", Culture));
        Add(facts, T("Zellchemie", "Cell chemistry"), battery.Chemistry);
        return facts;
    }

    /// <summary>"92 % der ursprünglichen Kapazität".</summary>
    private static string HealthText(double health) =>
        F("{0} % der ursprünglichen Kapazität", "{0} % of the original capacity", health.ToString("0", Culture));

    // ---- Pieces -------------------------------------------------------------------------------------------------------------

    /// <summary>A card with an optional title line (icon and name) and the facts; none when there are no facts and no title.</summary>
    private static List<Control> Card(string? title, string? icon, IReadOnlyList<MatFact> facts)
    {
        if (facts.Count == 0 && title is null)
        {
            return [];
        }

        var stack = new StackPanel { Spacing = 6 };
        if (title is not null)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 4) };
            line.Children.Add(new MatIcon { Icon = icon ?? "info", Size = 18 }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"));
            line.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg - 1, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(line);
        }

        if (facts.Count > 0)
        {
            stack.Children.Add(new MatFacts { Facts = facts, LabelWidth = 190 });
        }

        return [new Border { Child = stack, Padding = new Thickness(20, 14) }.Themed("MatCard")];
    }

    private static void Add(List<MatFact> facts, string label, string? value, bool mono = false)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            facts.Add(new MatFact(label, value.Trim(), mono));
        }
    }

    private static string? Join(string separator, params string?[] parts)
    {
        var present = parts.Where(part => !string.IsNullOrWhiteSpace(part)).ToList();
        return present.Count == 0 ? null : string.Join(separator, present);
    }

    private static string? Cache(int? kilobytes) => kilobytes switch
    {
        null or <= 0 => null,
        < 1024 => $"{kilobytes} KB",
        _ => $"{(kilobytes.Value / 1024.0).ToString("0.#", Culture)} MB",
    };

    private static string Speed(long bitsPerSecond) => bitsPerSecond >= 1_000_000_000
        ? $"{(bitsPerSecond / 1e9).ToString("0.#", Culture)} Gbit/s"
        : $"{(bitsPerSecond / 1e6).ToString("0", Culture)} Mbit/s";

    private static string DisplayText(DisplaySummary display) => display.Width is { } && display.Height is { } ? $"{display.Name} ({DisplayDetail(display)})" : display.Name;

    private static string DisplayDetail(DisplaySummary display) =>
        Join(" · ", display.Width is { } width && display.Height is { } height ? $"{width} × {height}" : null,
            display.RefreshHz is { } hz ? $"{hz.ToString("0", Culture)} Hz" : null) ?? "–";

    /// <summary>After "Läuft seit" (dative): "1 Tag, 4 Std.", "3 Tagen, 4 Std.", "2 Std. 5 Min." (English after "Running for": "1 day, 4 h").</summary>
    public static string Uptime(TimeSpan uptime) => uptime.TotalDays >= 1
        ? (int)uptime.TotalDays == 1
            ? F("1 Tag, {0} Std.", "1 day, {0} h", uptime.Hours)
            : F("{0} Tagen, {1} Std.", "{0} days, {1} h", (int)uptime.TotalDays, uptime.Hours)
        : SensorFormat.Duration(uptime.TotalSeconds);

    /// <summary>
    /// "Läuft seit": this computer's uptime of now (from its boot time); another computer's at the moment it shared its summary, with that moment
    /// ("3 Tagen, 4 Std. (Stand 14:28)") – it may have been switched off since.
    /// </summary>
    private static string? UptimeText(OsSummary? os, DateTimeOffset? sharedAt)
    {
        if (os?.UptimeAt(sharedAt ?? AppClock.UtcNow) is not { } uptime)
        {
            return null;
        }

        return sharedAt is { } moment ? F("{0} (Stand {1})", "{0} (as of {1})", Uptime(uptime), Ui.FormatTime(moment)) : Uptime(uptime);
    }
}
