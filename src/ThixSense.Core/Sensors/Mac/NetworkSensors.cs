using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Models;
using ThixSense.Core.SystemInfo.Mac;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The names of the network interfaces and the primary one (pure).</summary>
internal static class NetworkNames
{
    /// <summary>"WLAN (en0)" from the network service of the interface, else the interface's own name ("en5").</summary>
    public static string DisplayName(string interfaceName, IReadOnlyList<MacNetworkService>? services)
    {
        var service = services?.Where(item => item.Interface == interfaceName).OrderBy(item => item.ServiceOrder ?? int.MaxValue).FirstOrDefault();
        return service is null ? interfaceName : $"{service.Name} ({interfaceName})";
    }

    /// <summary>
    /// The primary interface: the first network service (by the order of the network settings) whose interface is up and has an address – what
    /// macOS routes through; without the services the interface that is up and moved the most bytes; else the first one; null without any.
    /// </summary>
    public static string? PrimaryInterface(IReadOnlyList<InterfaceCounters> interfaces, IReadOnlyList<MacNetworkService>? services)
    {
        if (PrimaryByService(interfaces, services) is { } primary)
        {
            return primary;
        }

        var busiest = interfaces.Where(item => item.IsUp).OrderByDescending(item => item.BytesReceived + item.BytesSent).FirstOrDefault();
        return busiest.Name ?? interfaces.FirstOrDefault().Name;
    }

    /// <summary>The primary interface by the network services alone (null when they do not tell).</summary>
    public static string? PrimaryByService(IReadOnlyList<InterfaceCounters> interfaces, IReadOnlyList<MacNetworkService>? services)
    {
        var up = interfaces.Where(item => item.IsUp).Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        return services?
            .Where(service => service.HasAddress && service.Interface is not null && up.Contains(service.Interface))
            .OrderBy(service => service.ServiceOrder ?? int.MaxValue)
            .Select(service => service.Interface)
            .FirstOrDefault();
    }
}

/// <summary>
/// Every shown network interface ("net/en0"): download and upload (B/s, every tick over the real elapsed time from the 64-bit IFMIB counters) and
/// the bytes received and sent since it came up (GB). The names and the primary interface come from system_profiler's network services, read
/// rarely in the background (10 s after the start, then every 10 minutes and after an interface came or went); when they change, the hub
/// discovers again.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class NetworkSensors : IMacSensorGroup
{
    private const double Gibibyte = 1024.0 * 1024 * 1024;
    private static readonly TimeSpan FirstRefreshDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, InterfaceCounters> _previous = new(StringComparer.Ordinal);
    private readonly DateTime _createdAt = DateTime.UtcNow;
    private long _previousTimestamp;
    private string _signature = "";
    private Task? _refresh;
    private DateTime _refreshedAt = DateTime.MinValue;

    public string Area => "network";

    public void Discover(MacCatalogBuilder catalog)
    {
        _previous.Clear();
        _previousTimestamp = Stopwatch.GetTimestamp();
        var interfaces = Shown(NetworkCounters.ReadAll());
        var services = SystemProfiler.LastNetworkServices;
        _signature = Signature(interfaces, services);
        if (NetworkNames.PrimaryInterface(interfaces, services) is { } primary)
        {
            catalog.PrimaryNetworkKey = $"net/{primary}";
        }

        foreach (var counters in interfaces)
        {
            var key = $"net/{counters.Name}";
            catalog.AddHardware(key, NetworkNames.DisplayName(counters.Name, services), HardwareKind.Network);
            catalog.AddSensor($"{key}/download", key, "Download", SensorKind.Throughput);
            catalog.AddSensor($"{key}/upload", key, "Upload", SensorKind.Throughput);
            catalog.AddSensor($"{key}/received", key, "Empfangen", SensorKind.Data);
            catalog.AddSensor($"{key}/sent", key, "Gesendet", SensorKind.Data);
            _previous[counters.Name] = counters;
        }
    }

    public void Poll(MacTick tick)
    {
        var interfaces = Shown(NetworkCounters.ReadAll());
        if (!_previous.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(interfaces.Select(item => item.Name)))
        {
            tick.HardwareChanged = true;
            _refreshedAt = DateTime.MinValue; // name the new interface soon
        }

        var seconds = Stopwatch.GetElapsedTime(_previousTimestamp, tick.Timestamp).TotalSeconds;
        _previousTimestamp = tick.Timestamp;
        foreach (var counters in interfaces)
        {
            if (!_previous.TryGetValue(counters.Name, out var before))
            {
                continue;
            }

            var key = $"net/{counters.Name}";
            tick.Set($"{key}/download", MacSensorMath.Rate(before.BytesReceived, counters.BytesReceived, seconds));
            tick.Set($"{key}/upload", MacSensorMath.Rate(before.BytesSent, counters.BytesSent, seconds));
            tick.Set($"{key}/received", counters.BytesReceived / Gibibyte);
            tick.Set($"{key}/sent", counters.BytesSent / Gibibyte);
            _previous[counters.Name] = counters;
        }

        if (Signature(interfaces, SystemProfiler.LastNetworkServices) != _signature)
        {
            tick.HardwareChanged = true; // new names or another primary interface
        }

        RefreshServicesWhenDue();
    }

    public void Dispose()
    {
    }

    private static List<InterfaceCounters> Shown(List<InterfaceCounters> interfaces) =>
        [.. interfaces.Where(NetworkCounters.IsShown).OrderBy(item => item.Index)];

    /// <summary>What the catalog shows of the network: the names and the primary interface the services name (not the traffic: it changes).</summary>
    private static string Signature(List<InterfaceCounters> interfaces, IReadOnlyList<MacNetworkService>? services) =>
        string.Join('|', interfaces.Select(item => NetworkNames.DisplayName(item.Name, services))) + "#" + NetworkNames.PrimaryByService(interfaces, services);

    /// <summary>Reads the network services in the background when it is due (never on the polling thread: system_profiler takes a second).</summary>
    private void RefreshServicesWhenDue()
    {
        var now = DateTime.UtcNow;
        if (_refresh is { IsCompleted: false } || now - _createdAt < FirstRefreshDelay || now - _refreshedAt < RefreshInterval)
        {
            return;
        }

        _refreshedAt = now;
        _refresh = Task.Run(SystemProfiler.ReadNetworkServices);
    }
}
