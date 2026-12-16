using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>How the sensor service answered.</summary>
internal enum ServiceAvailability
{
    NotInstalled,
    NotRunning,
    Connected,

    /// <summary>It speaks an older protocol: ThixSense reads in its own process and says "Sensordienst aktualisieren".</summary>
    Outdated,

    /// <summary>It speaks a newer protocol (another account's ThixSense updated it): ThixSense reads in its own process and says "ThixSense aktualisieren".</summary>
    Newer,

    /// <summary>The pipe's server is not the service's process (someone else took the name): never used.</summary>
    Untrusted,

    /// <summary>It runs but did not answer (still opening LibreHardwareMonitor, or stuck).</summary>
    NoAnswer,
}

/// <summary>The result of <see cref="ServiceSensorSource.Connect"/>: the connected source, or why there is none.</summary>
internal sealed record ServiceConnection(ServiceAvailability Availability, ServiceSensorSource? Source = null, string? Detail = null);

/// <summary>
/// The client of the sensor service (pipe "ThixSense.Sensors", <see cref="SensorProtocol"/>): connects within 500 ms, trusts the pipe only when its
/// server process is the service's process from the service control manager (GetNamedPipeServerProcessId = dwProcessId; a user's process that
/// took the name is never read), says hello (another protocol → <see cref="ServiceAvailability.Outdated"/>), then reads the catalog and polls the
/// values. Every request waits at most 2 s; a broken pipe throws (the composite source falls back to its own process). Used only from one thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ServiceSensorSource : RawSensorSource
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);

    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private RawCatalog _catalog = RawCatalog.Empty;

    private ServiceSensorSource(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        _writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
    }

    /// <summary>What the service said about itself.</summary>
    public ServiceHello Hello { get; private set; } = new(0, "", null, false, false);

    public override SourceStatus Status => Hello switch
    {
        { Error: { Length: > 0 } error } => new SourceStatus(T("Sensordienst", "Sensor service"), SourceState.Limited,
            F("Der Sensordienst kann die Sensoren gerade nicht lesen ({0}) – ThixSense liest, was ohne Rechte geht.",
                "The sensor service can’t read the sensors right now ({0}) – ThixSense reads what works without rights.", error),
            T("Der Sensordienst versucht es regelmäßig erneut; hilft das nicht, Windows neu starten.",
                "The sensor service keeps trying; if that doesn’t help, restart Windows.")),
        { PawnIoLoaded: true } => new SourceStatus(T("Sensordienst", "Sensor service"), SourceState.Full,
            F("Alle Sensoren über den Sensordienst (Version {0}).", "All sensors through the sensor service (version {0}).", Hello.Version)),
        _ => new SourceStatus(T("Sensordienst", "Sensor service"), SourceState.Limited,
            T("Der Sensordienst läuft, aber der Treiber PawnIO fehlt – keine CPU-Temperaturen, Spannungen und Mainboard-Lüfter.",
                "The sensor service is running, but the PawnIO driver is missing – no CPU temperatures, voltages or motherboard fans."),
            T("PawnIO einrichten (Einstellungen › Sensoren).", "Set up PawnIO (Settings › Sensors).")),
    };

    /// <summary>
    /// Connects to the service. <paramref name="trustedProcessId"/>: the process the pipe's server must be (null = the running service's process
    /// from the service control manager; the console host of a developer gives its own id).
    /// </summary>
    public static ServiceConnection Connect(string pipeName = SensorServiceManager.PipeName, int? trustedProcessId = null, TimeSpan? timeout = null)
    {
        var expected = trustedProcessId;
        if (expected is null)
        {
            var service = ServiceControl.Query(SensorServiceManager.ServiceName);
            switch (service.State)
            {
                case ServiceRunState.NotInstalled:
                    return new ServiceConnection(ServiceAvailability.NotInstalled);
                case ServiceRunState.Running when service.ProcessId > 0:
                    expected = service.ProcessId;
                    break;
                case ServiceRunState.Starting:
                    return new ServiceConnection(ServiceAvailability.NoAnswer, Detail: "Der Sensordienst startet.");
                default:
                    return new ServiceConnection(ServiceAvailability.NotRunning);
            }
        }

        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect((int)(timeout ?? ConnectTimeout).TotalMilliseconds);
            if (!WindowsNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcessId) || serverProcessId != expected)
            {
                Log.Warning($"The pipe {pipeName} is served by process {serverProcessId}, not by the sensor service ({expected}): not used");
                pipe.Dispose();
                return new ServiceConnection(ServiceAvailability.Untrusted, Detail: "Die Verbindung kommt nicht vom Sensordienst.");
            }

            var source = new ServiceSensorSource(pipe);
            source.Hello = SensorProtocol.ParseHello(source.Request(SensorProtocol.HelloRequest(AppInfo.Version)));
            return new ServiceConnection(ServiceAvailability.Connected, source);
        }
        catch (TimeoutException)
        {
            pipe.Dispose();
            return new ServiceConnection(ServiceAvailability.NoAnswer, Detail: "Der Sensordienst antwortet nicht.");
        }
        catch (SensorProtocolException exception) when (exception.IsVersionMismatch)
        {
            pipe.Dispose();
            return new ServiceConnection(exception.IsServiceNewer ? ServiceAvailability.Newer : ServiceAvailability.Outdated, Detail: exception.Message);
        }
        catch (Exception exception) when (exception is IOException or SensorProtocolException or UnauthorizedAccessException or OperationCanceledException)
        {
            pipe.Dispose();
            return new ServiceConnection(ServiceAvailability.NoAnswer, Detail: exception.Message);
        }
    }

    public override RawCatalog DiscoverRaw()
    {
        _catalog = SensorProtocol.ParseCatalog(Request(SensorProtocol.CatalogRequest()));
        return _catalog;
    }

    public override bool PollRaw(IDictionary<string, double> values)
    {
        var (catalogVersion, polled, error) = SensorProtocol.ParseValues(Request(SensorProtocol.PollRequest()));
        foreach (var (key, value) in polled)
        {
            values[key] = value;
        }

        // the service failed or works again: its status changes (and the catalog follows with its version)
        var errorChanged = error != Hello.Error;
        Hello = Hello with { Error = error };
        return catalogVersion == _catalog.Version && !errorChanged;
    }

    /// <summary>Closes the connection – never throws (the writer would flush into a pipe the service already closed).</summary>
    public override void Dispose()
    {
        foreach (var disposable in new IDisposable[] { _reader, _writer, _pipe })
        {
            try
            {
                disposable.Dispose();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // the pipe is already broken
            }
        }
    }

    /// <summary>One request and its answer line (at most <see cref="RequestTimeout"/>; a broken or silent pipe is an IOException).</summary>
    private string Request(string line)
    {
        using var cancel = new CancellationTokenSource(RequestTimeout);
        try
        {
            _writer.WriteLineAsync(line.AsMemory(), cancel.Token).GetAwaiter().GetResult();
            var answer = _reader.ReadLineAsync(cancel.Token).AsTask().GetAwaiter().GetResult();
            if (answer is { Length: > SensorProtocol.MaxAnswerLength })
            {
                throw new IOException("Die Antwort des Sensordienstes ist zu lang.");
            }

            return answer ?? throw new IOException("Der Sensordienst hat die Verbindung beendet.");
        }
        catch (OperationCanceledException)
        {
            throw new IOException("Der Sensordienst antwortet nicht.");
        }
    }
}
