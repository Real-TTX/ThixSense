using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// The temperature sensors of Apple Silicon through the private IOHIDEventSystemClient API (exported by IOKit.framework; callable from any process
/// that is not sandboxed, no entitlement; Intel Macs and VMs have no such services). The client, the matched services and their names are KEPT:
/// exelban/stats #3485 found that creating the client on every poll cost about 76 % of a core on macOS 27. It discovers again every 60 s (every
/// 5 s while a service gave no event or nothing was found) and after a sleep (<see cref="Reset"/>). Ownership: the client (Create) is released at
/// the end, the matching dictionary (Create) after SetMatching, the services array (Copy) is kept while its borrowed services are used, every
/// CopyProperty / CopyEvent result is released at once. SetMatching always comes before CopyServices: an unfiltered client also lists keyboards.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class HidTemperatureReader : IDisposable
{
    private const int UsagePageAppleVendor = 0xff00; // kHIDPage_AppleVendor
    private const int UsageTemperatureSensor = 5;    // kHIDUsage_AppleVendor_TemperatureSensor
    private const long EventTypeTemperature = 15;    // kIOHIDEventTypeTemperature

    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private nint _client;
    private nint _services;
    private (nint Service, string Name)[] _sensors = [];
    private DateTime _discoveredAt;
    private bool _missingEvents;

    private HidTemperatureReader()
    {
    }

    /// <summary>Whether this macOS exports the private functions (checked once; a future macOS or Rosetta may lack them).</summary>
    public static bool IsAvailable { get; } =
        MacNative.HasExport(MacNative.IOKitLibrary, "IOHIDEventSystemClientCreate")
        && MacNative.HasExport(MacNative.IOKitLibrary, "IOHIDEventSystemClientSetMatching")
        && MacNative.HasExport(MacNative.IOKitLibrary, "IOHIDEventSystemClientCopyServices")
        && MacNative.HasExport(MacNative.IOKitLibrary, "IOHIDServiceClientCopyProperty")
        && MacNative.HasExport(MacNative.IOKitLibrary, "IOHIDServiceClientCopyEvent")
        && MacNative.HasExport(MacNative.IOKitLibrary, "IOHIDEventGetFloatValue");

    /// <summary>The names found at the last discovery (unique: a repeated "Product" gets " #2", " #3").</summary>
    public IReadOnlyList<string> Names => [.. _sensors.Select(sensor => sensor.Name)];

    /// <summary>A reader, or null when the API is missing or no service matches (Intel, VM).</summary>
    public static HidTemperatureReader? TryCreate()
    {
        if (!IsAvailable)
        {
            return null;
        }

        var reader = new HidTemperatureReader();
        if (reader.Discover())
        {
            return reader;
        }

        reader.Dispose();
        return null;
    }

    /// <summary>Every sensor (name → °C), implausible values left out. Discovers again when it is due.</summary>
    public Dictionary<string, double> Read()
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        var interval = _missingEvents || _sensors.Length == 0 ? RetryInterval : DiscoveryInterval;
        if (DateTime.UtcNow - _discoveredAt >= interval)
        {
            Discover();
        }

        _missingEvents = false;
        const uint field = (uint)(EventTypeTemperature << 16); // IOHIDEventFieldBase(type)
        foreach (var (service, name) in _sensors)
        {
            var hidEvent = MacNative.IOHIDServiceClientCopyEvent(service, EventTypeTemperature, 0, 0);
            if (hidEvent == 0)
            {
                _missingEvents = true;
                continue;
            }

            double raw;
            try
            {
                raw = MacNative.IOHIDEventGetFloatValue(hidEvent, field);
            }
            finally
            {
                CoreFoundation.Release(hidEvent);
            }

            if (HidSensorNames.Normalize(name, raw) is { } value)
            {
                values[name] = value;
            }
        }

        return values;
    }

    /// <summary>Drops the client (after a sleep): the next <see cref="Read"/> discovers again.</summary>
    public void Reset()
    {
        CoreFoundation.Release(_services);
        CoreFoundation.Release(_client);
        _services = 0;
        _client = 0;
        _sensors = [];
        _discoveredAt = DateTime.MinValue;
    }

    public void Dispose() => Reset();

    private bool Discover()
    {
        Reset();
        _discoveredAt = DateTime.UtcNow;
        _client = MacNative.IOHIDEventSystemClientCreate(0);
        if (_client == 0 || !SetMatching())
        {
            return false;
        }

        _services = MacNative.IOHIDEventSystemClientCopyServices(_client);
        var sensors = new List<(nint, string)>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var productKey = CoreFoundation.CreateString("Product");
        try
        {
            foreach (var service in CoreFoundation.ArrayItems(_services))
            {
                var product = MacNative.IOHIDServiceClientCopyProperty(service, productKey);
                var name = CoreFoundation.ToText(product)?.Trim();
                CoreFoundation.Release(product);
                if (string.IsNullOrEmpty(name) || HidSensorNames.IsIgnored(name))
                {
                    continue;
                }

                seen[name] = seen.TryGetValue(name, out var count) ? count + 1 : 1;
                sensors.Add((service, HidSensorNames.Unique(name, seen[name])));
            }
        }
        finally
        {
            CoreFoundation.Release(productKey);
        }

        _sensors = [.. sensors];
        return _sensors.Length > 0;
    }

    private bool SetMatching()
    {
        var matching = CoreFoundation.CreateMutableDictionary();
        var page = CoreFoundation.CreateNumber(UsagePageAppleVendor);
        var usage = CoreFoundation.CreateNumber(UsageTemperatureSensor);
        try
        {
            if (matching == 0 || page == 0 || usage == 0)
            {
                return false;
            }

            CoreFoundation.SetValue(matching, "PrimaryUsagePage", page);
            CoreFoundation.SetValue(matching, "PrimaryUsage", usage);
            MacNative.IOHIDEventSystemClientSetMatching(_client, matching);
            return true;
        }
        finally
        {
            CoreFoundation.Release(matching);
            CoreFoundation.Release(page);
            CoreFoundation.Release(usage);
        }
    }
}

/// <summary>The rules for the IOHID temperature sensor names (pure: tested everywhere).</summary>
internal static class HidSensorNames
{
    /// <summary>
    /// The group of a sensor by its "Product" name: CPU – "pACC MTR Temp Sensor N" (P cluster), "eACC MTR Temp Sensor N" (E cluster) and the
    /// SoC ("SOC MTR Temp Sensor N", "PMGR SOC Die Temp Sensor N", "ANE MTR …", "ISP MTR …", "PMU tdie N" / "PMU2 tdie N": die probes of the
    /// power-management units); GPU – "GPU MTR Temp Sensor N"; storage – "NAND CH0 temp"; battery – "gas gauge battery"; board – the rest
    /// ("PMU tdev N" board thermistors, "PMU TP…").
    /// </summary>
    public static SmcGroup GroupOf(string name)
    {
        if (ClusterOf(name) is not null)
        {
            return SmcGroup.Cpu;
        }

        if (name.StartsWith("GPU", StringComparison.Ordinal))
        {
            return SmcGroup.Gpu;
        }

        if (name.StartsWith("NAND", StringComparison.Ordinal))
        {
            return SmcGroup.Storage;
        }

        if (name.Contains("battery", StringComparison.OrdinalIgnoreCase) || name.Contains("gas gauge", StringComparison.OrdinalIgnoreCase))
        {
            return SmcGroup.Battery;
        }

        var isSoc = name.Contains("tdie", StringComparison.Ordinal) || name.StartsWith("SOC", StringComparison.Ordinal)
            || name.StartsWith("PMGR", StringComparison.Ordinal) || name.StartsWith("ANE", StringComparison.Ordinal)
            || name.StartsWith("ISP", StringComparison.Ordinal);
        return isSoc ? SmcGroup.Cpu : SmcGroup.Mainboard;
    }

    /// <summary>'P' for "pACC …", 'E' for "eACC …" (a CPU cluster sensor), else null.</summary>
    public static char? ClusterOf(string name)
    {
        if (name.StartsWith("pACC", StringComparison.Ordinal))
        {
            return 'P';
        }

        return name.StartsWith("eACC", StringComparison.Ordinal) ? 'E' : null;
    }

    /// <summary>"PMU tcal" holds a calibration constant (about 51.8 °C), never a measurement.</summary>
    public static bool IsIgnored(string name) => name.EndsWith("tcal", StringComparison.Ordinal);

    /// <summary>The unique name of the <paramref name="occurrence"/>-th service with that Product name: "PMU tdie1", "PMU tdie1 #2".</summary>
    public static string Unique(string name, int occurrence) => occurrence <= 1 ? name : $"{name} #{occurrence}";

    /// <summary>
    /// The temperature to show (°C), or null when it is implausible. A PMU "tdevN" sometimes reports raw sp78 (°C × 256): above 130 it is
    /// divided by 256. Plausible: 0 &lt; t &lt; 150.
    /// </summary>
    public static double? Normalize(string name, double value)
    {
        if (!double.IsFinite(value))
        {
            return null;
        }

        if (value > 130 && name.Contains("tdev", StringComparison.Ordinal))
        {
            value /= 256;
        }

        return value is > 0 and < 150 ? value : null;
    }
}
