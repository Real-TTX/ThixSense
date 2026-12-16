using System.Globalization;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// Collects the hardware and the sensors the readers of the macOS source find and builds the <see cref="SensorCatalog"/> (pure): the hardware a
/// sensor names but nobody added gets a placeholder, hardware without sensors is left out, the hardware is ordered (processor and its clusters,
/// graphics, memory, drives, network, battery, fans, power, board), the sensors of one hardware by kind (level, temperature, load, clock, power …)
/// and then in the order they were added, and the roles are assigned (<see cref="MacSensorRoles"/>).
/// </summary>
internal sealed class MacCatalogBuilder
{
    public const string CpuKey = "mac/cpu";
    public const string MemoryKey = "mac/memory";
    public const string BoardKey = "mac/board";
    public const string PowerKey = "mac/power";
    public const string BatteryKey = "mac/battery";
    public const string FansKey = "mac/fans";
    public const string FallbackGpuKey = "gpu/0";
    public const string FallbackDiskKey = "disk/internal";

    private static readonly HardwareKind[] HardwareOrder =
    [
        HardwareKind.Cpu, HardwareKind.Gpu, HardwareKind.Memory, HardwareKind.Storage, HardwareKind.Network, HardwareKind.Battery, HardwareKind.Cooler,
        HardwareKind.PowerSupply, HardwareKind.Motherboard, HardwareKind.Controller, HardwareKind.System,
    ];

    private static readonly SensorKind[] SensorOrder =
    [
        SensorKind.Level, SensorKind.Temperature, SensorKind.Load, SensorKind.Clock, SensorKind.Power, SensorKind.Voltage, SensorKind.Current,
        SensorKind.Fan, SensorKind.Control, SensorKind.Throughput, SensorKind.Data, SensorKind.SmallData, SensorKind.Energy, SensorKind.Factor,
        SensorKind.TimeSpan, SensorKind.Frequency, SensorKind.Flow, SensorKind.Humidity, SensorKind.Noise,
    ];

    private readonly List<HardwareInfo> _hardware = [];
    private readonly List<SensorInfo> _sensors = [];
    private readonly HashSet<string> _sensorKeys = new(StringComparer.Ordinal);
    private readonly HashSet<char> _clusters = [];
    private readonly string _gpuFallbackName;

    /// <param name="chipName">"Apple M3 Pro" or the Intel brand string (the name of the processor).</param>
    public MacCatalogBuilder(string chipName, bool isAppleSilicon)
    {
        IsIntel = !isAppleSilicon;
        IsAppleSilicon = isAppleSilicon;
        var chip = chipName.Trim().Length > 0 ? chipName.Trim() : T("Prozessor", "Processor");
        _gpuFallbackName = isAppleSilicon && chipName.Trim().Length > 0 ? $"{chip} GPU" : T("Grafik", "Graphics");
        AddHardware(CpuKey, chip, HardwareKind.Cpu);
        AddHardware(MemoryKey, T("Arbeitsspeicher", "Memory"), HardwareKind.Memory);
        AddHardware(BatteryKey, T("Akku", "Battery"), HardwareKind.Battery);
        AddHardware(FansKey, T("Lüfter", "Fans"), HardwareKind.Cooler);
        AddHardware(PowerKey, T("Stromversorgung", "Power supply"), HardwareKind.PowerSupply);
        AddHardware(BoardKey, T("Mainboard", "Motherboard"), HardwareKind.Motherboard);
    }

    public bool IsIntel { get; }

    public bool IsAppleSilicon { get; }

    /// <summary>The hardware key of the first GPU (set by the GPU reader); null = the placeholder "gpu/0".</summary>
    public string? GpuKey { get; set; }

    /// <summary>The hardware key of the internal disk (set by the disk reader); null = the placeholder "disk/internal".</summary>
    public string? InternalDiskKey { get; set; }

    /// <summary>The hardware key of the primary network interface (set by the network reader).</summary>
    public string? PrimaryNetworkKey { get; set; }

    /// <summary>The sensor of the system power (set by the SMC reader).</summary>
    public string? SystemPowerKey { get; set; }

    /// <summary>Whether the battery reader found a battery.</summary>
    public bool HasBattery { get; set; }

    public IReadOnlyList<SensorInfo> Sensors => _sensors;

    public bool Contains(string sensorKey) => _sensorKeys.Contains(sensorKey);

    /// <summary>Adds a piece of hardware; a key that is already there keeps its first name.</summary>
    public void AddHardware(string key, string name, HardwareKind kind, string? parentKey = null)
    {
        if (_hardware.Exists(hardware => hardware.Key == key))
        {
            return;
        }

        _hardware.Add(new HardwareInfo(key, name, kind, parentKey));
    }

    /// <summary>A CPU cluster of Apple Silicon ('P', 'E', 'M'): hardware "mac/cpu/P" ("P-Cluster") under the processor.</summary>
    public void AddCluster(char tier)
    {
        if (tier is not ('P' or 'E' or 'M'))
        {
            return;
        }

        _clusters.Add(tier);
        AddHardware(ClusterKey(tier), $"{tier}-Cluster", HardwareKind.Cpu, CpuKey);
    }

    /// <summary>The hardware of a cluster when this Mac has it, else the processor.</summary>
    public string ClusterOrCpu(char? tier) => tier is { } cluster && _clusters.Contains(cluster) ? ClusterKey(cluster) : CpuKey;

    /// <summary>
    /// The hardware of an SMC or IOHID sensor: processor (a core sensor in its cluster), graphics, memory, the internal disk, battery; power,
    /// voltage and current of the board and the supply go to "Stromversorgung", temperatures of the board, the air and Wi-Fi to "Mainboard".
    /// </summary>
    public string HardwareOf(SmcGroup group, SmcQuantity quantity, char? coreKind = null) => group switch
    {
        SmcGroup.Cpu => ClusterOrCpu(coreKind),
        SmcGroup.Gpu => GpuKey ?? FallbackGpuKey,
        SmcGroup.Memory => MemoryKey,
        SmcGroup.Storage => InternalDiskKey ?? FallbackDiskKey,
        SmcGroup.Battery => BatteryKey,
        SmcGroup.PowerSupply => PowerKey,
        _ => quantity == SmcQuantity.Temperature ? BoardKey : PowerKey,
    };

    /// <summary>Adds a sensor (a key that is already there is ignored: the first reader wins).</summary>
    public void AddSensor(string key, string hardwareKey, string name, SensorKind kind)
    {
        if (!_sensorKeys.Add(key))
        {
            return;
        }

        _sensors.Add(new SensorInfo(key, hardwareKey, name, kind));
    }

    /// <summary>The catalog: placeholders, used hardware only, ordered, with the roles.</summary>
    public SensorCatalog Build(long version)
    {
        foreach (var key in _sensors.Select(sensor => sensor.HardwareKey).Distinct(StringComparer.Ordinal).ToList())
        {
            AddHardware(key, PlaceholderName(key), PlaceholderKind(key));
        }

        var used = _sensors.Select(sensor => sensor.HardwareKey).ToHashSet(StringComparer.Ordinal);
        var kept = _hardware.Where(hardware => used.Contains(hardware.Key) || _hardware.Exists(child => child.ParentKey == hardware.Key && used.Contains(child.Key)))
            .ToList();
        var hardwareOrder = OrderHardware(kept);
        var position = hardwareOrder.Select((hardware, index) => (hardware.Key, index)).ToDictionary(item => item.Key, item => item.index, StringComparer.Ordinal);
        var ordered = _sensors.Select((sensor, sequence) => (sensor, sequence))
            .OrderBy(item => position[item.sensor.HardwareKey])
            .ThenBy(item => Array.IndexOf(SensorOrder, item.sensor.Kind))
            .ThenBy(item => item.sequence)
            .Select(item => item.sensor)
            .ToList();
        var context = new MacRoleContext(IsIntel, PrimaryNetworkKey, InternalDiskKey, SystemPowerKey);
        var roles = MacSensorRoles.Assign([.. ordered.Select(sensor => sensor.Key)], context);
        var sensors = ordered.Select((sensor, index) => sensor with
        {
            Role = roles.TryGetValue(sensor.Key, out var role) ? role : SensorRole.None,
            Order = index,
        }).ToList();
        return new SensorCatalog(hardwareOrder, sensors, version);
    }

    /// <summary>"P-Kern 2" before "P-Kern 10": numbers inside names compare as numbers.</summary>
    public static int NaturalCompare(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return string.CompareOrdinal(left, right);
        }

        var index = 0;
        var other = 0;
        while (index < left.Length && other < right.Length)
        {
            if (char.IsAsciiDigit(left[index]) && char.IsAsciiDigit(right[other]))
            {
                var leftEnd = index;
                var rightEnd = other;
                while (leftEnd < left.Length && char.IsAsciiDigit(left[leftEnd]))
                {
                    leftEnd++;
                }

                while (rightEnd < right.Length && char.IsAsciiDigit(right[rightEnd]))
                {
                    rightEnd++;
                }

                var leftNumber = decimal.Parse(left.AsSpan(index, Math.Min(leftEnd - index, 20)), NumberStyles.None, CultureInfo.InvariantCulture);
                var rightNumber = decimal.Parse(right.AsSpan(other, Math.Min(rightEnd - other, 20)), NumberStyles.None, CultureInfo.InvariantCulture);
                if (leftNumber != rightNumber)
                {
                    return leftNumber.CompareTo(rightNumber);
                }

                index = leftEnd;
                other = rightEnd;
                continue;
            }

            if (left[index] != right[other])
            {
                return left[index].CompareTo(right[other]);
            }

            index++;
            other++;
        }

        return (left.Length - index).CompareTo(right.Length - other);
    }

    private static string ClusterKey(char tier) => $"{CpuKey}/{tier}";

    private string PlaceholderName(string key) => key switch
    {
        FallbackDiskKey => T("Interne SSD", "Internal SSD"),
        _ when key.StartsWith("gpu/", StringComparison.Ordinal) => _gpuFallbackName,
        _ when key.StartsWith("disk/", StringComparison.Ordinal) => T("Laufwerk", "Drive"),
        _ when key.StartsWith("net/", StringComparison.Ordinal) => key[4..],
        _ => key,
    };

    private static HardwareKind PlaceholderKind(string key) => key switch
    {
        _ when key.StartsWith("gpu/", StringComparison.Ordinal) => HardwareKind.Gpu,
        _ when key.StartsWith("disk/", StringComparison.Ordinal) => HardwareKind.Storage,
        _ when key.StartsWith("net/", StringComparison.Ordinal) => HardwareKind.Network,
        _ => HardwareKind.Motherboard,
    };

    /// <summary>By kind (<see cref="HardwareOrder"/>), children right after their parent, else in the order they were added.</summary>
    private static List<HardwareInfo> OrderHardware(List<HardwareInfo> hardware)
    {
        var roots = hardware.Where(item => item.ParentKey is null || !hardware.Exists(parent => parent.Key == item.ParentKey))
            .Select((item, sequence) => (item, sequence))
            .OrderBy(entry => Array.IndexOf(HardwareOrder, entry.item.Kind))
            .ThenBy(entry => entry.sequence)
            .Select(entry => entry.item);
        var result = new List<HardwareInfo>();
        foreach (var root in roots)
        {
            result.Add(root);
            result.AddRange(hardware.Where(child => child.ParentKey == root.Key));
        }

        return result;
    }
}
