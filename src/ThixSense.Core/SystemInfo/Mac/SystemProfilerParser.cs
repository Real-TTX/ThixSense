using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThixSense.Core.Models;

namespace ThixSense.Core.SystemInfo.Mac;

/// <summary>
/// Reads the JSON of <c>system_profiler -json SPHardwareDataType SPDisplaysDataType SPMemoryDataType SPNVMeDataType SPSerialATADataType
/// SPPowerDataType SPNetworkDataType</c> (pure: tested with fixtures on every system). Every section is optional and every field may be missing or
/// change its type between macOS versions (number_processors is a number on Intel and a text on Apple Silicon), numbers come localized ("3,7 GHz",
/// "500,28 GB"). Personal fields – serial numbers, UUIDs, MAC and IP addresses, volume names – are never read into the result.
/// </summary>
internal static partial class SystemProfilerParser
{
    private static readonly Dictionary<string, string> JedecManufacturers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x80CE"] = "Samsung",
        ["0x00CE"] = "Samsung",
        ["0x80AD"] = "SK hynix",
        ["0x00AD"] = "SK hynix",
        ["0x802C"] = "Micron",
        ["0x002C"] = "Micron",
        ["0x859B"] = "Crucial",
        ["0x02FE"] = "Elpida",
        ["0x830B"] = "Nanya",
        ["0x0198"] = "Kingston",
        ["0x029E"] = "Corsair",
        ["0x04CD"] = "G.Skill",
    };

    /// <summary>The profile, or null when the text is not the JSON of system_profiler.</summary>
    public static MacProfile? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return new MacProfile(Hardware(Items(root, "SPHardwareDataType").FirstOrDefault()), Gpus(Items(root, "SPDisplaysDataType")),
                Memory(Items(root, "SPMemoryDataType")), Drives(root), Power(Items(root, "SPPowerDataType")), Network(Items(root, "SPNetworkDataType")));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---- sections ---------------------------------------------------------------------------------------------------------

    private static MacHardwareProfile? Hardware(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var processors = Property(item, "number_processors").ValueKind == JsonValueKind.Number ? Integer(item, "number_processors") : null;
        return new MacHardwareProfile(Text(item, "machine_name"), Text(item, "machine_model"), Text(item, "chip_type"), Text(item, "cpu_type"),
            ClockMhz(Text(item, "current_processor_speed")), processors, Integer(item, "packages"), Kilobytes(Text(item, "l2_cache_core")),
            Kilobytes(Text(item, "l3_cache")), BinarySize(Text(item, "physical_memory")), Text(item, "boot_rom_version"));
    }

    private static List<MacGpuProfile> Gpus(IEnumerable<JsonElement> items) =>
    [
        .. items.Select(item => new MacGpuProfile(
            Text(item, "sppci_model") ?? Text(item, "_name") ?? "GPU",
            Vendor(Text(item, "spdisplays_vendor") ?? Text(item, "sppci_vendor")),
            Integer(item, "sppci_cores"),
            BinarySize(Text(item, "spdisplays_vram") ?? Text(item, "_spdisplays_vram")),
            [.. Items(item, "spdisplays_ndrvs").Select(Display)])),
    ];

    private static MacDisplayProfile Display(JsonElement display)
    {
        var connection = Text(display, "spdisplays_connection_type") ?? "";
        var type = Text(display, "spdisplays_display_type");
        var isInternal = connection == "spdisplays_internal" || (type ?? "").Contains("built", StringComparison.OrdinalIgnoreCase);
        var size = Resolution(Text(display, "_spdisplays_pixels")) ?? Resolution(Text(display, "spdisplays_pixelresolution"))
            ?? Resolution(Text(display, "spdisplays_resolution")) ?? Resolution(Text(display, "_spdisplays_resolution"));
        var refresh = RefreshHz(Text(display, "_spdisplays_resolution")) ?? RefreshHz(Text(display, "spdisplays_resolution"));
        return new MacDisplayProfile(DisplayName(Text(display, "_name"), type, isInternal), size?.Width, size?.Height, refresh,
            YesNo(Text(display, "spdisplays_main")) == true, isInternal);
    }

    /// <summary>
    /// Apple Silicon: one item { "SPMemoryDataType": "18 GB", "dimm_type": "LPDDR5", "dimm_manufacturer": "Hynix" } (unified memory). Intel: an item
    /// with "is_memory_upgradeable" and "_items" = the slots { "_name": "BANK 0/ChannelA-DIMM0", "dimm_size": "8 GB", "dimm_speed": "2667 MHz",
    /// "dimm_type": "DDR4", "dimm_manufacturer": "0x80CE", "dimm_part_number": "0x4D34…" }; an empty slot has dimm_size "empty".
    /// </summary>
    private static MacMemoryProfile? Memory(IEnumerable<JsonElement> items)
    {
        var item = items.FirstOrDefault();
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var modules = Items(item, "_items")
            .Select(module => new MacMemoryModule(Text(module, "_name") ?? "", BinarySize(Text(module, "dimm_size")), Text(module, "dimm_type"),
                (int?)ClockMhz(Text(module, "dimm_speed")), Manufacturer(Text(module, "dimm_manufacturer")), PartNumber(Text(module, "dimm_part_number"))))
            .Where(module => module.SizeBytes is > 0)
            .ToList();
        var total = BinarySize(Text(item, "SPMemoryDataType")) ?? (modules.Count > 0 ? modules.Sum(module => module.SizeBytes ?? 0) : null);
        return new MacMemoryProfile(total, Text(item, "dimm_type") ?? modules.FirstOrDefault()?.Type, Manufacturer(Text(item, "dimm_manufacturer")),
            YesNo(Text(item, "is_memory_upgradeable")), modules);
    }

    /// <summary>NVMe and SATA: controllers → "_items" = drives (Apple Silicon: SPSerialATADataType is empty). Drives without a size (optical) are left out.</summary>
    private static List<MacDriveProfile> Drives(JsonElement root)
    {
        var nvme = Items(root, "SPNVMeDataType").SelectMany(controller => Items(controller, "_items"))
            .Select(drive => Drive(drive, "NVMe", DriveKind.Nvme));
        var sata = Items(root, "SPSerialATADataType").SelectMany(controller => Items(controller, "_items"))
            .Select(drive => Drive(drive, "SATA", MediumKind(Text(drive, "spsata_medium_type"))));
        return [.. nvme.Concat(sata).Where(drive => drive.SizeBytes is > 0)];
    }

    private static MacDriveProfile Drive(JsonElement drive, string protocol, DriveKind kind) => new(
        (Text(drive, "device_model") ?? Text(drive, "_name") ?? protocol).Trim(),
        Text(drive, "bsd_name"),
        Long(drive, "size_in_bytes") ?? DecimalSize(Text(drive, "size")),
        protocol,
        kind,
        YesNo(Text(drive, "removable_media")) == true || YesNo(Text(drive, "detachable_drive")) == true);

    /// <summary>"_name": "spbattery_information" (charge and health info) and "sppower_ac_charger_information"; desktops have no battery item.</summary>
    private static MacPowerProfile? Power(IEnumerable<JsonElement> items)
    {
        JsonElement battery = default, charger = default;
        foreach (var item in items)
        {
            var name = Text(item, "_name");
            if (name == "spbattery_information")
            {
                battery = item;
            }
            else if (name == "sppower_ac_charger_information")
            {
                charger = item;
            }
        }

        if (battery.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var charge = Property(battery, "sppower_battery_charge_info");
        var health = Property(battery, "sppower_battery_health_info");
        return new MacPowerProfile(Integer(health, "sppower_battery_cycle_count"), Text(health, "sppower_battery_health"),
            Percent(Text(health, "sppower_battery_health_maximum_capacity")), Integer(charge, "sppower_battery_state_of_charge"),
            YesNo(Text(charge, "sppower_battery_is_charging")), Integer(charger, "sppower_ac_charger_watts"));
    }

    /// <summary>One item per network service: "_name" ("WLAN"), "interface" ("en0"), "type" ("AirPort"), whether it has an address, the order.</summary>
    private static List<MacNetworkService> Network(IEnumerable<JsonElement> items) =>
    [
        .. items.Select(item => new MacNetworkService(
            (Text(item, "_name") ?? "").Trim(),
            Text(item, "interface"),
            Text(item, "type"),
            Items(item, "ip_address").Any() || Items(Property(item, "IPv4"), "Addresses").Any(),
            Integer(item, "spnetwork_service_order"),
            NetworkSpeed(Text(Property(item, "Ethernet"), "MediaSubType"))))
            .Where(service => service.Name.Length > 0),
    ];

    // ---- values -----------------------------------------------------------------------------------------------------------

    /// <summary>A memory size as macOS writes it, in binary units ("18 GB" = 18 GiB, "1536 MB", "256 KB", "1 TB"), or null.</summary>
    public static long? BinarySize(string? text) => Size(text, 1024);

    /// <summary>A drive size in decimal units ("500,28 GB" = 500.28 × 10⁹ bytes), or null.</summary>
    public static long? DecimalSize(string? text) => Size(text, 1000);

    /// <summary>A clock: "3,7 GHz" → 3700, "2.3 GHz" → 2300, "2667 MHz" → 2667; null when there is none.</summary>
    public static double? ClockMhz(string? text)
    {
        var match = NumberWithUnit().Match(text ?? "");
        if (!match.Success || ParseNumber(match.Groups[1].Value) is not { } number)
        {
            return null;
        }

        return match.Groups[2].Value.ToUpperInvariant() switch
        {
            "GHZ" => number * 1000,
            "MHZ" => number,
            "KHZ" => number / 1000,
            _ => null,
        };
    }

    /// <summary>Width and height from "3024 x 1964", "2560 x 1664 Retina", "1512 x 982 @ 120.00Hz", "spdisplays_3024x1964Retina"; null otherwise.</summary>
    public static (int Width, int Height)? Resolution(string? text)
    {
        var match = ResolutionPattern().Match(text ?? "");
        if (!match.Success)
        {
            return null;
        }

        var width = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var height = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return width > 0 && height > 0 ? (width, height) : null;
    }

    /// <summary>The refresh rate of "1512 x 982 @ 120.00Hz" (120), or null.</summary>
    public static double? RefreshHz(string? text)
    {
        var match = RefreshPattern().Match(text ?? "");
        return match.Success && ParseNumber(match.Groups[1].Value) is > 0 and < 1000 and var hertz ? hertz : null;
    }

    /// <summary>"87 %", "87%", "87" → 87; null otherwise.</summary>
    public static double? Percent(string? text)
    {
        var match = LeadingNumber().Match(text ?? "");
        return match.Success && ParseNumber(match.Groups[1].Value) is >= 0 and <= 1000 and var percent ? percent : null;
    }

    /// <summary>The link speed of an Ethernet "MediaSubType": "1000baseT" → 10⁹, "10GbaseT" → 10¹⁰, "2500Base-T" → 2.5 × 10⁹, "100baseTX" → 10⁸.</summary>
    public static long? NetworkSpeed(string? mediaSubType)
    {
        var match = MediaSubTypePattern().Match(mediaSubType ?? "");
        if (!match.Success || ParseNumber(match.Groups[1].Value) is not { } number)
        {
            return null;
        }

        return (long)(number * (match.Groups[2].Success && match.Groups[2].Value.Length > 0 ? 1e9 : 1e6));
    }

    /// <summary>A memory maker: names stay ("Hynix"), JEDEC codes become names ("0x80CE" → "Samsung"), unknown codes and placeholders are null.</summary>
    public static string? Manufacturer(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value is "-" || value.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        return JedecManufacturers.TryGetValue(value, out var name) ? name : null;
    }

    /// <summary>A part number: hex-encoded ASCII ("0x4D3437…" → "M471A1G43DB1-CTD") is decoded; placeholders are null.</summary>
    public static string? PartNumber(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value is "-" || value.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || value.Length % 2 != 0)
        {
            return value;
        }

        try
        {
            var bytes = Convert.FromHexString(value.AsSpan(2));
            if (!bytes.All(item => item == 0 || item is >= 0x20 and <= 0x7E))
            {
                return value;
            }

            var decoded = Encoding.ASCII.GetString(bytes).Trim('\0', ' ');
            return decoded.Length > 0 ? decoded : null;
        }
        catch (FormatException)
        {
            return value;
        }
    }

    /// <summary>
    /// The name of a screen: an external one by its name ("DELL U2723QE"); a built-in one by its panel type when macOS says it
    /// ("spdisplays_built-in-liquid-retina-xdr" → "Liquid Retina XDR"), else "Integriertes Display" instead of the bare "Color LCD".
    /// </summary>
    public static string DisplayName(string? name, string? displayType, bool isInternal)
    {
        var given = name?.Trim() ?? "";
        if (!isInternal && given.Length > 0)
        {
            return given;
        }

        if (PanelName(displayType) is { } panel)
        {
            return panel;
        }

        return given.Length == 0 || given == "Color LCD" ? (isInternal ? T("Integriertes Display", "Built-in display") : T("Bildschirm", "Display")) : given;
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------

    private static string? PanelName(string? displayType)
    {
        if (string.IsNullOrWhiteSpace(displayType))
        {
            return null;
        }

        var bare = displayType.Replace("spdisplays_", "", StringComparison.Ordinal)
            .Replace("built-in", "", StringComparison.OrdinalIgnoreCase)
            .Replace("built_in", "", StringComparison.OrdinalIgnoreCase);
        var words = CamelHump().Replace(bare, "$1 $2") // "retinaLCD" → "retina LCD"
            .Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.ToLowerInvariant() switch
            {
                "lcd" or "xdr" or "led" or "oled" => word.ToUpperInvariant(),
                _ => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant(),
            })
            .ToList();
        return words.Count > 0 ? string.Join(' ', words) : null;
    }

    private static DriveKind MediumKind(string? medium)
    {
        var value = medium ?? "";
        if (value.Contains("solid", StringComparison.OrdinalIgnoreCase) || value.Contains("ssd", StringComparison.OrdinalIgnoreCase))
        {
            return DriveKind.Ssd;
        }

        return value.Contains("rotational", StringComparison.OrdinalIgnoreCase) ? DriveKind.Hdd : DriveKind.Unknown;
    }

    /// <summary>"sppci_vendor_Apple" → "Apple", "sppci_vendor_amd" → "AMD", "AMD (0x1002)" → "AMD", "Intel" stays.</summary>
    private static string? Vendor(string? vendor)
    {
        if (string.IsNullOrWhiteSpace(vendor))
        {
            return null;
        }

        var name = vendor.Replace("sppci_vendor_", "", StringComparison.Ordinal).Split(" (")[0].Trim();
        return name.ToLowerInvariant() switch
        {
            "amd" or "ati" => "AMD",
            "intel" => "Intel",
            "apple" => "Apple",
            "nvidia" => "NVIDIA",
            _ => name,
        };
    }

    private static int? Kilobytes(string? text) => BinarySize(text) is { } bytes && bytes / 1024 <= int.MaxValue ? (int)(bytes / 1024) : null;

    private static long? Size(string? text, double factor)
    {
        var match = NumberWithUnit().Match(text ?? "");
        if (!match.Success || ParseNumber(match.Groups[1].Value) is not { } number)
        {
            return null;
        }

        var exponent = match.Groups[2].Value.ToUpperInvariant() switch
        {
            "B" or "BYTES" => 0,
            "KB" => 1,
            "MB" => 2,
            "GB" => 3,
            "TB" => 4,
            _ => -1,
        };
        return exponent < 0 ? null : (long)Math.Round(number * Math.Pow(factor, exponent));
    }

    /// <summary>A number with "," or "." as the decimal separator (the last of both is the decimal one when both appear).</summary>
    private static double? ParseNumber(string text)
    {
        var value = text.Trim();
        var comma = value.LastIndexOf(',');
        var dot = value.LastIndexOf('.');
        if (comma >= 0 && dot >= 0)
        {
            value = comma > dot ? value.Replace(".", "", StringComparison.Ordinal).Replace(',', '.') : value.Replace(",", "", StringComparison.Ordinal);
        }
        else
        {
            value = value.Replace(',', '.');
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement element, string name)
    {
        var property = Property(element, name);
        return property.ValueKind == JsonValueKind.Array ? property.EnumerateArray().ToList() : [];
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement element, string name)
    {
        var value = Property(element, name);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "TRUE",
            JsonValueKind.False => "FALSE",
            _ => null,
        };
    }

    private static int? Integer(JsonElement element, string name) =>
        Long(element, name) is { } value and >= int.MinValue and <= int.MaxValue ? (int)value : null;

    /// <summary>A whole number at the start of the value ("18", 212, "70 W"); null when the value does not start with one.</summary>
    private static long? Long(JsonElement element, string name)
    {
        var match = LeadingInteger().Match(Text(element, name) ?? "");
        return match.Success && long.TryParse(match.Value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>"Yes"/"No", "TRUE"/"FALSE", "spdisplays_yes"/"…_no" → bool; null otherwise.</summary>
    private static bool? YesNo(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null => null,
        "yes" or "true" or "ja" => true,
        "no" or "false" or "nein" => false,
        var value when value.EndsWith("_yes", StringComparison.Ordinal) => true,
        var value when value.EndsWith("_no", StringComparison.Ordinal) => false,
        _ => null,
    };

    [GeneratedRegex(@"^\s*([0-9]+(?:[.,][0-9]+)*)\s*([A-Za-z]+)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberWithUnit();

    [GeneratedRegex(@"(\d{2,5})\s*[xX×]\s*(\d{2,5})", RegexOptions.CultureInvariant)]
    private static partial Regex ResolutionPattern();

    [GeneratedRegex(@"@\s*([0-9]+(?:[.,][0-9]+)?)\s*Hz", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RefreshPattern();

    [GeneratedRegex(@"^\s*([0-9]+(?:[.,][0-9]+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"^\s*-?[0-9]+(?=$|[^0-9.,]|[.,][^0-9]|[.,]$)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingInteger();

    [GeneratedRegex(@"^([0-9]+(?:\.[0-9]+)?)\s*(G)?base", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MediaSubTypePattern();

    [GeneratedRegex(@"([a-z])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex CamelHump();
}
