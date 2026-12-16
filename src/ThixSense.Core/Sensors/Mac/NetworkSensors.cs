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
/// Every shown network interface ("net/en0"): download and upload (B/s, every tick over the real elapsed time from the 64-bit IFMIB counters – at
/// least 100 ms, the baseline stays over a new discovery: <see cref="CounterWindow{T}"/>) and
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

    private readonly CounterWindow<Dictionary<string, InterfaceCounters>> _window = new();
    private readonly DateTime _createdAt = DateTime.UtcNow;
    private HashSet<string> _discovered = new(StringComparer.Ordinal);
    private string _signature = "";
    private Task? _refresh;
    private DateTime _refreshedAt = DateTime.MinValue;

    public string Area => "network";

    public void Discover(MacCatalogBuilder catalog)
    {
        var interfaces = Shown(NetworkCounters.ReadAll());
        var services = SystemProfiler.LastNetworkServices;
        _signature = Signature(interfaces, services);
        _discovered = interfaces.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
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
            catalog.AddSensor($"{key}/received", key, T("Empfangen", "Received"), SensorKind.Data);
            catalog.AddSensor($"{key}/sent", key, T("Gesendet", "Sent"), SensorKind.Data);
        }
    }

    public void Poll(MacTick tick)
    {
        var interfaces = Shown(NetworkCounters.ReadAll());
        var timestamp = Stopwatch.GetTimestamp();
        if (!_discovered.SetEquals(interfaces.Select(item => item.Name)))
        {
            tick.HardwareChanged = true;
            _refreshedAt = DateTime.MinValue; // name the new interface soon
        }

        if (Signature(interfaces, SystemProfiler.LastNetworkServices) != _signature)
        {
            tick.HardwareChanged = true; // new names or another primary interface
        }

        RefreshServicesWhenDue();
        var current = new Dictionary<string, InterfaceCounters>(StringComparer.Ordinal);
        foreach (var counters in interfaces)
        {
            current[counters.Name] = counters;
            tick.Set($"net/{counters.Name}/received", counters.BytesReceived / Gibibyte);
            tick.Set($"net/{counters.Name}/sent", counters.BytesSent / Gibibyte);
        }

        if (_window.Advance(current, timestamp, tick.AfterSleep) is not { } window)
        {
            _window.RepeatLast(tick); // too soon after the last poll (a new discovery in this tick): the rates of the last full window
            return;
        }

        foreach (var (name, counters) in current)
        {
            if (!window.Previous.TryGetValue(name, out var before))
            {
                continue; // a new interface: rates from the next poll on
            }

            _window.Set(tick, $"net/{name}/download", MacSensorMath.Rate(before.BytesReceived, counters.BytesReceived, window.Seconds));
            _window.Set(tick, $"net/{name}/upload", MacSensorMath.Rate(before.BytesSent, counters.BytesSent, window.Seconds));
        }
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
