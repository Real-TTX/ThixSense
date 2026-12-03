using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.ServiceProcess;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.Sensors.Windows.Lhm;

/// <summary>
/// The sensor service's work (research §4.1): one thread owns LibreHardwareMonitor with what needs rights (CPU, mainboard with SuperIO and EC,
/// drives, memory modules – through PawnIO), polls every second and publishes an immutable <see cref="ServiceState"/>; the pipe server hands it
/// to every client (the protocol is read-only). Without PawnIO the CPU keeps only its loads, like the app without rights. The same host runs
/// under the service control manager (<see cref="SensorWindowsService"/>) and – for development – as a normal process ("--console").
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SensorServiceHost
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>Runs until <paramref name="cancellationToken"/>. <paramref name="console"/>: a normal process of the current user.</summary>
    public static async Task RunAsync(bool console, CancellationToken cancellationToken, string pipeName = SensorServiceManager.PipeName)
    {
        var hello = new ServiceHello(SensorProtocol.Version, AppInfo.Version, PawnIoState.InstalledVersion()?.ToString(3), PawnIoState.IsDeviceAvailable(),
            ElevationService.IsElevated);
        Log.Info($"Sensor service {hello.Version} starting ({(console ? "console" : "service")}, PawnIO {hello.PawnIoVersion ?? "-"}, " +
                 $"loaded {hello.PawnIoLoaded}, elevated {hello.Elevated})");
        var state = ServiceState.Starting(hello);
        var poller = new Thread(() => Poll(hello, published => Volatile.Write(ref state, published), cancellationToken))
        {
            IsBackground = true,
            Name = "ThixSense sensor service",
            Priority = ThreadPriority.AboveNormal,
        };
        poller.Start();

        using var identity = console ? WindowsIdentity.GetCurrent() : null;
        await SensorPipeServer.RunAsync(pipeName, () => Volatile.Read(ref state), identity?.User, cancellationToken).ConfigureAwait(false);
        poller.Join(TimeSpan.FromSeconds(5));
        Log.Info("Sensor service stopped");
    }

    private static void Poll(ServiceHello hello, Action<ServiceState> publish, CancellationToken cancellationToken)
    {
        var limited = !hello.PawnIoLoaded;
        using var reader = new LhmReader(LhmGroups.Service);
        RawCatalog catalog;
        try
        {
            reader.Open();
            reader.Refresh();
            catalog = reader.Catalog(limited, new HashSet<string>());
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error("The sensor service could not open LibreHardwareMonitor", exception);
            return;
        }

        Log.Info($"Sensor service: {catalog.Hardware.Count} hardware, {catalog.Sensors.Count} sensors");
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                var values = new Dictionary<string, double>();
                if (!reader.Update(values))
                {
                    reader.Refresh();
                    catalog = reader.Catalog(limited, new HashSet<string>());
                    values.Clear();
                    reader.Update(values);
                    Log.Info($"Sensor service: hardware changed – {catalog.Hardware.Count} hardware, {catalog.Sensors.Count} sensors");
                }

                publish(new ServiceState(hello, catalog, values, DateTimeOffset.UtcNow));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Warning($"Sensor service poll failed: {exception.GetType().Name}: {exception.Message}");
            }

            var wait = PollInterval - Stopwatch.GetElapsedTime(started);
            cancellationToken.WaitHandle.WaitOne(wait > TimeSpan.FromMilliseconds(50) ? wait : TimeSpan.FromMilliseconds(50));
        }
    }
}

/// <summary>
/// "ThixSense.exe --sensor-service" under the service control manager (LocalSystem): returns from OnStart at once – opening LibreHardwareMonitor
/// and the pipe run on the worker – and stops it on stop and shutdown. No event log source (its own log in the service folder).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class SensorWindowsService : ServiceBase
{
    private CancellationTokenSource? _stop;
    private Task? _worker;

    public SensorWindowsService()
    {
        ServiceName = SensorServiceManager.ServiceName;
        AutoLog = false;
        CanStop = true;
        CanShutdown = true;
        CanPauseAndContinue = false;
    }

    protected override void OnStart(string[] args)
    {
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _worker = Task.Run(() => SensorServiceHost.RunAsync(console: false, token), CancellationToken.None);
    }

    protected override void OnStop() => StopWorker();

    protected override void OnShutdown() => StopWorker();

    private void StopWorker()
    {
        _stop?.Cancel();
        try
        {
            _worker?.Wait(TimeSpan.FromSeconds(10));
        }
        catch (AggregateException exception)
        {
            Log.Warning($"The sensor service ended with an error: {exception.InnerException?.Message}");
        }
    }
}
