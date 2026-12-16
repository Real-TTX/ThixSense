namespace ThixSense.Core.Sensors.Mac;

/// <summary>Where an SMC or IOHID sensor belongs (the hardware of the catalog: processor, graphics, memory, drive, battery, board, power).</summary>
internal enum SmcGroup
{
    Cpu,
    Gpu,
    Memory,
    Storage,
    Battery,
    Ambient,
    Wireless,
    PowerSupply,
    Mainboard,
}

/// <summary>What an SMC key measures (by its first letter).</summary>
internal enum SmcQuantity
{
    Temperature,
    Power,
    Voltage,
    Current,
}

/// <summary>A described SMC key. <see cref="IsKnown"/>: from the name tables (else the generic name "SMC Tx9z").</summary>
/// <param name="CoreKind">'P' / 'E' for a CPU core temperature, 'G' for a GPU sensor of the chip tables, else null.</param>
internal sealed record SmcKeyDescription(string Key, string Name, SmcGroup Group, SmcQuantity Quantity, bool IsKnown, char? CoreKind = null);

/// <summary>
/// What the SMC keys mean (pure: no native call). Names from exelban/stats Modules/Sensors/values.swift (MIT) and acidanthera VirtualSMC's
/// SMCSensorKeys.txt for Intel; iSMC (GPL-3.0) confirmed them and is not copied. Apple Silicon keys depend on the chip generation: Tp09 is
/// E-core 1 on M1 but P-core 3 on M2/M4. M5/M6 have no table here: their keys get generic names by prefix until verified on hardware.
/// Every other key: first letter T = temperature, P = power, V = voltage, I = current (F = fans: <see cref="FanKeys"/>); the group follows the
/// second letter (<see cref="GroupOf"/>).
/// </summary>
internal static class SmcKeyCatalog
{
    /// <summary>Keys that hold a constant (calibration) value and are never shown. TR0Z = HID "PMU tcal".</summary>
    public static readonly HashSet<string> ConstantKeys = new(StringComparer.Ordinal) { "TR0Z" };

    private static readonly Dictionary<string, (string Name, string English, SmcGroup Group)> Shared = new(StringComparer.Ordinal)
    {
        // power (PSTR reads 0 on a Mac Studio: then PDTR / PD0R – MacSensorRoles.SystemPowerKey)
        ["PSTR"] = ("System gesamt", "System total", SmcGroup.PowerSupply),
        ["PDTR"] = ("Netzteil (DC-Eingang)", "Power supply (DC in)", SmcGroup.PowerSupply),
        ["PD0R"] = ("Mainboard-Schiene S0", "Motherboard rail S0", SmcGroup.PowerSupply),
        ["PPBR"] = ("Akku", "Battery", SmcGroup.Battery),
        ["PMTR"] = ("Speicher gesamt", "Memory total", SmcGroup.Memory),
        ["PDBR"] = ("Display-Hintergrundbeleuchtung", "Display backlight", SmcGroup.PowerSupply),
        ["PBwo"] = ("Display-Hintergrundbeleuchtung", "Display backlight", SmcGroup.PowerSupply),
        ["PU1R"] = ("Thunderbolt links", "Thunderbolt left", SmcGroup.PowerSupply),
        ["PU2R"] = ("Thunderbolt rechts", "Thunderbolt right", SmcGroup.PowerSupply),
        ["PZD1"] = ("DRAM (Die 1)", "DRAM (die 1)", SmcGroup.Memory),
        ["PZD2"] = ("DRAM (Die 2)", "DRAM (die 2)", SmcGroup.Memory),

        // voltage and current
        ["VD0R"] = ("DC-Eingang", "DC in", SmcGroup.PowerSupply),
        ["VP0R"] = ("12-V-Schiene", "12 V rail", SmcGroup.PowerSupply),
        ["VBAT"] = ("Akku", "Battery", SmcGroup.Battery),
        ["ID0R"] = ("DC-Eingang", "DC in", SmcGroup.PowerSupply),
        ["IBAC"] = ("Akku", "Battery", SmcGroup.Battery),
        ["IPBR"] = ("Akku", "Battery", SmcGroup.Battery),
        ["IU1R"] = ("Thunderbolt links", "Thunderbolt left", SmcGroup.PowerSupply),
        ["IU2R"] = ("Thunderbolt rechts", "Thunderbolt right", SmcGroup.PowerSupply),

        // temperatures of both platforms
        ["TB0T"] = ("Akku", "Battery", SmcGroup.Battery),
        ["TB1T"] = ("Akku 1", "Battery 1", SmcGroup.Battery),
        ["TB2T"] = ("Akku 2", "Battery 2", SmcGroup.Battery),
        ["TW0P"] = ("WLAN-Modul", "Wi-Fi module", SmcGroup.Wireless),
    };

    private static readonly Dictionary<string, (string Name, string English, SmcGroup Group)> Intel = new(StringComparer.Ordinal)
    {
        ["TC0P"] = ("CPU (Nähe)", "CPU (proximity)", SmcGroup.Cpu),
        ["TC0D"] = ("CPU-Diode", "CPU diode", SmcGroup.Cpu),
        ["TC0E"] = ("CPU-Diode (virtuell)", "CPU diode (virtual)", SmcGroup.Cpu),
        ["TC0F"] = ("CPU-Diode (gefiltert)", "CPU diode (filtered)", SmcGroup.Cpu),
        ["TC0H"] = ("CPU-Kühlkörper", "CPU heatsink", SmcGroup.Cpu),
        ["TCAD"] = ("CPU-Package", "CPU package", SmcGroup.Cpu),
        ["TCXC"] = ("CPU-Kerne (Maximum, PECI)", "CPU cores (maximum, PECI)", SmcGroup.Cpu),
        ["TCXc"] = ("CPU-Kerne (Maximum)", "CPU cores (maximum)", SmcGroup.Cpu),
        ["TCSA"] = ("System Agent", "System Agent", SmcGroup.Cpu),
        ["TCGC"] = ("Intel-Grafik (PECI)", "Intel graphics (PECI)", SmcGroup.Gpu),
        ["TG0P"] = ("GPU (Nähe)", "GPU (proximity)", SmcGroup.Gpu),
        ["TG0D"] = ("GPU-Diode", "GPU diode", SmcGroup.Gpu),
        ["TG0H"] = ("GPU-Kühlkörper", "GPU heatsink", SmcGroup.Gpu),
        ["TGDD"] = ("GPU AMD Radeon", "GPU AMD Radeon", SmcGroup.Gpu),
        ["TM0P"] = ("Speicher (Nähe)", "Memory (proximity)", SmcGroup.Memory),
        ["Tm0P"] = ("Mainboard", "Motherboard", SmcGroup.Mainboard),
        ["TA0P"] = ("Umgebung", "Ambient", SmcGroup.Ambient),
        ["TA0V"] = ("Umgebungsluft", "Ambient air", SmcGroup.Ambient),
        ["TL0P"] = ("Display (Nähe)", "Display (proximity)", SmcGroup.Mainboard),
        ["TPCD"] = ("PCH-Die", "PCH die", SmcGroup.Mainboard),
        ["TH0P"] = ("Laufwerk (Nähe)", "Drive (proximity)", SmcGroup.Storage),
        ["TH0a"] = ("SSD A", "SSD A", SmcGroup.Storage),
        ["TH0b"] = ("SSD B", "SSD B", SmcGroup.Storage),
        ["TH0x"] = ("SSD", "SSD", SmcGroup.Storage),
        ["Ts0P"] = ("Handballenauflage", "Palm rest", SmcGroup.Mainboard),
        ["Ts1P"] = ("Handballenauflage 2", "Palm rest 2", SmcGroup.Mainboard),
        ["Th1H"] = ("Heatpipe 1", "Heat pipe 1", SmcGroup.Cpu),
        ["Th2H"] = ("Heatpipe 2", "Heat pipe 2", SmcGroup.Cpu),
        ["PCPC"] = ("CPU-Package", "CPU package", SmcGroup.Cpu),
        ["PCPT"] = ("CPU-Package gesamt", "CPU package total", SmcGroup.Cpu),
        ["PCTR"] = ("CPU gesamt", "CPU total", SmcGroup.Cpu),
        ["PC0C"] = ("CPU-Kerne", "CPU cores", SmcGroup.Cpu),
        ["PC0R"] = ("CPU (High Side)", "CPU (high side)", SmcGroup.Cpu),
        ["PCPG"] = ("Intel-Grafik", "Intel graphics", SmcGroup.Gpu),
        ["PCGC"] = ("Intel-Grafik", "Intel graphics", SmcGroup.Gpu),
        ["PG0R"] = ("GPU", "GPU", SmcGroup.Gpu),
        ["PC3C"] = ("RAM", "RAM", SmcGroup.Memory),
        ["VC0C"] = ("CPU-Kern", "CPU core", SmcGroup.Cpu),
        ["VCAC"] = ("CPU IA", "CPU IA", SmcGroup.Cpu),
        ["VCSC"] = ("CPU System Agent", "CPU System Agent", SmcGroup.Cpu),
        ["VG0C"] = ("GPU", "GPU", SmcGroup.Gpu),
        ["VM0R"] = ("Speicher", "Memory", SmcGroup.Memory),
        ["Vb0R"] = ("CMOS-Batterie", "CMOS battery", SmcGroup.Mainboard),
        ["IC0R"] = ("CPU (High Side)", "CPU (high side)", SmcGroup.Cpu),
        ["IG0R"] = ("GPU (High Side)", "GPU (high side)", SmcGroup.Gpu),
    };

    private static readonly Dictionary<string, (string Name, string English, SmcGroup Group)> AppleSiliconCommon = new(StringComparer.Ordinal)
    {
        ["TaLP"] = ("Luftstrom links", "Airflow left", SmcGroup.Ambient),
        ["TaRF"] = ("Luftstrom rechts", "Airflow right", SmcGroup.Ambient),
        ["TH0x"] = ("SSD (NAND)", "SSD (NAND)", SmcGroup.Storage),
    };

    private static readonly Dictionary<MacChipFamily, Dictionary<string, (string Name, string English, SmcGroup Group, char Core)>> Chips = new()
    {
        [MacChipFamily.M1] = Table(
            efficiency: ["Tp09", "Tp0T"],
            performance: ["Tp01", "Tp05", "Tp0D", "Tp0H", "Tp0L", "Tp0P", "Tp0X", "Tp0b"],
            gpu: ["Tg05", "Tg0D", "Tg0L", "Tg0T"],
            memory: ["Tm02", "Tm06", "Tm08", "Tm09"]),
        [MacChipFamily.M2] = Table(
            efficiency: ["Tp1h", "Tp1t", "Tp1p", "Tp1l"],
            performance: ["Tp01", "Tp05", "Tp09", "Tp0D", "Tp0X", "Tp0b", "Tp0f", "Tp0j"],
            gpu: ["Tg0f", "Tg0j"],
            memory: []),
        [MacChipFamily.M3] = Table(
            efficiency: ["Te05", "Te0L", "Te0P", "Te0S"],
            performance: ["Tf04", "Tf09", "Tf0A", "Tf0B", "Tf0D", "Tf0E", "Tf44", "Tf49", "Tf4A", "Tf4B", "Tf4D", "Tf4E"],
            gpu: ["Tf14", "Tf18", "Tf19", "Tf1A", "Tf24", "Tf28", "Tf29", "Tf2A"],
            memory: []),
        [MacChipFamily.M4] = Table(
            efficiency: ["Te05", "Te0S", "Te09", "Te0H"],
            performance: ["Tp01", "Tp05", "Tp09", "Tp0D", "Tp0V", "Tp0Y", "Tp0b", "Tp0e"],
            gpu: ["Tg0G", "Tg0H", "Tg0K", "Tg0L", "Tg0d", "Tg0e", "Tg0j", "Tg0k"],
            memory: ["Tm0p", "Tm1p", "Tm2p"],
            gpuAliases: ["Tg1U", "Tg1k"]), // GPU 1 and 2 of M4 Pro/Max (Tg0G/Tg0H on the base M4)
    };

    /// <summary>The fan keys of fan <paramref name="index"/> (0 ≤ index &lt; FNum): actual, minimum, maximum and target speed (RPM; fpe2 on Intel,
    /// flt on Apple Silicon) and the name (F{i}ID, {fds, Intel only).</summary>
    public static (string Actual, string Minimum, string Maximum, string Target, string Name) FanKeys(int index) =>
        ($"F{index}Ac", $"F{index}Mn", $"F{index}Mx", $"F{index}Tg", $"F{index}ID");

    /// <summary>The quantity of a key by its first letter, or null for keys that are not sensors (F…, #KEY, B… and so on).</summary>
    public static SmcQuantity? QuantityOf(string key)
    {
        if (key.Length != 4)
        {
            return null;
        }

        return key[0] switch
        {
            'T' => SmcQuantity.Temperature,
            'P' => SmcQuantity.Power,
            'V' => SmcQuantity.Voltage,
            'I' => SmcQuantity.Current,
            _ => null,
        };
    }

    /// <summary>
    /// Describes a key for this chip, or null when it is not a sensor key. <paramref name="family"/> Unknown means an Apple Silicon chip whose
    /// name is not known (under Rosetta, or a new generation): generic names with the Apple Silicon groups.
    /// </summary>
    public static SmcKeyDescription? Describe(string key, MacChipFamily family)
    {
        if (QuantityOf(key) is not { } quantity || ConstantKeys.Contains(key))
        {
            return null;
        }

        var isIntel = family == MacChipFamily.Intel;
        if (!isIntel && Chips.TryGetValue(family, out var chip) && chip.TryGetValue(key, out var core))
        {
            return new SmcKeyDescription(key, T(core.Name, core.English), core.Group, quantity, true, core.Core == 'M' ? null : core.Core);
        }

        if (!isIntel && AppleSiliconCommon.TryGetValue(key, out var common))
        {
            return new SmcKeyDescription(key, T(common.Name, common.English), common.Group, quantity, true);
        }

        if (isIntel && Intel.TryGetValue(key, out var intel))
        {
            return new SmcKeyDescription(key, T(intel.Name, intel.English), intel.Group, quantity, true);
        }

        if (Shared.TryGetValue(key, out var shared))
        {
            return new SmcKeyDescription(key, T(shared.Name, shared.English), shared.Group, quantity, true);
        }

        if (isIntel && IntelCoreIndex(key) is { } coreIndex)
        {
            var name = key[3] == 'c' ? F("CPU-Kern {0} (roh)", "CPU core {0} (raw)", coreIndex) : F("CPU-Kern {0}", "CPU core {0}", coreIndex);
            return new SmcKeyDescription(key, name, SmcGroup.Cpu, quantity, true, 'P');
        }

        return new SmcKeyDescription(key, $"SMC {key}", GroupOf(key, isIntel), quantity, false);
    }

    /// <summary>The group of an unknown key by its second letter (Apple Silicon and Intel differ).</summary>
    public static SmcGroup GroupOf(string key, bool intel)
    {
        if (key.Length < 2)
        {
            return SmcGroup.Mainboard;
        }

        if (key[0] != 'T')
        {
            return key[1] switch
            {
                'C' => SmcGroup.Cpu,
                'G' => SmcGroup.Gpu,
                'M' or 'm' => SmcGroup.Memory,
                'B' or 'b' => SmcGroup.Battery,
                'H' => SmcGroup.Storage,
                _ => SmcGroup.PowerSupply,
            };
        }

        if (intel)
        {
            return key[1] switch
            {
                'C' => SmcGroup.Cpu,
                'G' => SmcGroup.Gpu,
                'M' or 'm' => SmcGroup.Memory,
                'B' => SmcGroup.Battery,
                'H' => SmcGroup.Storage,
                'A' => SmcGroup.Ambient,
                'W' => SmcGroup.Wireless,
                'p' => SmcGroup.PowerSupply,
                _ => SmcGroup.Mainboard,
            };
        }

        return key[1] switch
        {
            'p' or 'e' => SmcGroup.Cpu,     // M1/M2/M4 P- and E-cores, M3 E-cores (M3 P-cores and GPU share 'f')
            'g' => SmcGroup.Gpu,
            'm' => SmcGroup.Memory,
            'B' or 'G' => SmcGroup.Battery, // on Apple Silicon TG0B/TG0V … are the gas gauge
            'H' or 'S' => SmcGroup.Storage,
            'a' or 'A' => SmcGroup.Ambient,
            'W' => SmcGroup.Wireless,
            _ => SmcGroup.Mainboard,
        };
    }

    /// <summary>
    /// Sane values: temperatures 0 &lt; t &lt; 125 °C (0 = no sensor; Apple Silicon also reports −127 or garbage for unpopulated probes), power
    /// 0..2000 W, voltage 0..60 V, current 0..100 A. Applied at discovery (the key is dropped) and on every tick (the value is left out).
    /// </summary>
    public static bool IsPlausible(SmcQuantity quantity, double value) => double.IsFinite(value) && quantity switch
    {
        SmcQuantity.Temperature => value is > 0 and < 125,
        SmcQuantity.Power => value is >= 0 and < 2000,
        SmcQuantity.Voltage => value is >= 0 and < 60,
        SmcQuantity.Current => value is >= 0 and < 100,
        _ => false,
    };

    /// <summary>Whether a key is kept at discovery: plausible now, and an unknown power/voltage/current key does not read exactly 0 (mostly an
    /// unpopulated rail; a known one may read 0 – PPBR is 0 on mains power).</summary>
    public static bool IsKeptAtDiscovery(SmcKeyDescription description, double? value)
    {
        if (value is not { } number || !IsPlausible(description.Quantity, number))
        {
            return false;
        }

        return description.IsKnown || description.Quantity == SmcQuantity.Temperature || number != 0;
    }

    private static Dictionary<string, (string Name, string English, SmcGroup Group, char Core)> Table(string[] efficiency, string[] performance, string[] gpu,
        string[] memory, string[]? gpuAliases = null)
    {
        var table = new Dictionary<string, (string, string, SmcGroup, char)>(StringComparer.Ordinal);
        for (var index = 0; index < efficiency.Length; index++)
        {
            table[efficiency[index]] = ($"E-Kern {index + 1}", $"E-core {index + 1}", SmcGroup.Cpu, 'E');
        }

        for (var index = 0; index < performance.Length; index++)
        {
            table[performance[index]] = ($"P-Kern {index + 1}", $"P-core {index + 1}", SmcGroup.Cpu, 'P');
        }

        for (var index = 0; index < gpu.Length; index++)
        {
            table[gpu[index]] = ($"GPU {index + 1}", $"GPU {index + 1}", SmcGroup.Gpu, 'G');
        }

        for (var index = 0; index < (gpuAliases?.Length ?? 0); index++)
        {
            table[gpuAliases![index]] = ($"GPU {index + 1}", $"GPU {index + 1}", SmcGroup.Gpu, 'G');
        }

        for (var index = 0; index < memory.Length; index++)
        {
            table[memory[index]] = ($"Speicher {index + 1}", $"Memory {index + 1}", SmcGroup.Memory, 'M');
        }

        return table;
    }

    /// <summary>Intel per-core temperatures TC0C…TC9C / TC0c…TC9c (PECI digital sensors): TC0C = core 1.</summary>
    private static int? IntelCoreIndex(string key) =>
        key.Length == 4 && key[0] == 'T' && key[1] == 'C' && char.IsAsciiDigit(key[2]) && key[3] is 'C' or 'c' ? key[2] - '0' + 1 : null;
}
