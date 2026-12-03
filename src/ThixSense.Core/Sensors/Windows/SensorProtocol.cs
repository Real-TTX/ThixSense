using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ThixSense.Core.Business;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// What the sensor service says about itself (its answer to "hello"). <see cref="Error"/>: it cannot read the sensors now (LibreHardwareMonitor
/// did not open – it tries again); also in every answer to "poll", so a connected client learns when it fails or works again.
/// </summary>
internal sealed record ServiceHello(int Protocol, string Version, string? PawnIoVersion, bool PawnIoLoaded, bool Elevated, string? Error = null);

/// <summary>What the sensor service serves: its hello, the catalog and the values of its last poll (immutable; clients only read it).</summary>
internal sealed record ServiceState(ServiceHello Hello, RawCatalog Catalog, IReadOnlyDictionary<string, double> Values, DateTimeOffset Time)
{
    public static ServiceState Starting(ServiceHello hello) => new(hello, RawCatalog.Empty, new Dictionary<string, double>(), DateTimeOffset.MinValue);
}

/// <summary>
/// An answer of the sensor service ThixSense cannot use; <see cref="IsVersionMismatch"/>: the service speaks another protocol,
/// <see cref="ServerProtocol"/> (-1: unknown) – a higher one than this ThixSense means the service is newer.
/// </summary>
internal sealed class SensorProtocolException(string message, bool isVersionMismatch = false, int serverProtocol = -1) : Exception(message)
{
    public bool IsVersionMismatch { get; } = isVersionMismatch;

    public int ServerProtocol { get; } = serverProtocol;

    /// <summary>The service speaks a newer protocol than this ThixSense (ThixSense needs the update, not the service).</summary>
    public bool IsServiceNewer => IsVersionMismatch && ServerProtocol > SensorProtocol.Version;
}

/// <summary>
/// The protocol of the pipe "ThixSense.Sensors" (DESIGN, research §4.4): UTF-8 JSON, one message per line, the protocol version "v" in every
/// message. Read-only – no request changes anything:
/// <code>
/// → {"v":1,"type":"hello","client":"ThixSense","version":"…"}   ← {"v":1,"type":"hello","version":"…","pawnIo":"2.2.0","pawnIoLoaded":true,"elevated":true}
/// → {"v":1,"type":"catalog"}   ← {"v":1,"type":"catalog","catalogVersion":7,"hardware":[{"key","name","type","parent"}],"sensors":[{"key","hardware","name","type","index"}]}
/// → {"v":1,"type":"poll"}      ← {"v":1,"type":"values","catalogVersion":7,"time":"…","values":{"/amdcpu/0/temperature/2":54.5,…}}
/// </code>
/// Hello and values carry "error" while the service cannot read the sensors (an additional field: clients that do not know it ignore it).
/// Another "v" is answered with {"v":1,"type":"error","message":"protocol"} and the connection ends; the app then reads in its own process and
/// says "Sensordienst aktualisieren". Pure functions: the server (<see cref="Answer"/>) and the client (Parse…) are tested without a pipe.
/// </summary>
internal static class SensorProtocol
{
    public const int Version = SensorServiceManager.ProtocolVersion;

    /// <summary>The longest request a server reads (a longer line ends that client).</summary>
    public const int MaxRequestLength = 64 * 1024;

    /// <summary>The longest answer a client reads (about 300 values are 12 KB).</summary>
    public const int MaxAnswerLength = 8 * 1024 * 1024;

    public static string HelloRequest(string clientVersion, int protocol = Version) => Write(writer =>
    {
        Header(writer, protocol, "hello");
        writer.WriteString("client", "ThixSense");
        writer.WriteString("version", clientVersion);
    });

    public static string CatalogRequest(int protocol = Version) => Write(writer => Header(writer, protocol, "catalog"));

    public static string PollRequest(int protocol = Version) => Write(writer => Header(writer, protocol, "poll"));

    /// <summary>
    /// The server's answer to one request line and whether the connection ends after it: null line (the client left) or a line longer than
    /// <see cref="MaxRequestLength"/> → no answer, end; malformed JSON → error, end; another protocol version → "protocol" error, end; an unknown
    /// type → error, the connection stays.
    /// </summary>
    public static (string? Answer, bool Close) Answer(string? line, ServiceState state, int protocol = Version)
    {
        if (line is null || line.Length > MaxRequestLength)
        {
            return (null, true);
        }

        int version;
        string? type;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || !v.TryGetInt32(out version))
            {
                return (Error(protocol, "protocol"), true);
            }

            type = root.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String ? typeElement.GetString() : null;
        }
        catch (JsonException)
        {
            return (Error(protocol, "malformed"), true);
        }

        if (version != protocol)
        {
            return (Error(protocol, "protocol"), true);
        }

        return type switch
        {
            "hello" => (HelloAnswer(state.Hello, protocol), false),
            "catalog" => (CatalogAnswer(state.Catalog, protocol), false),
            "poll" => (ValuesAnswer(state, protocol), false),
            _ => (Error(protocol, "unknown"), false),
        };
    }

    public static string HelloAnswer(ServiceHello hello, int protocol = Version) => Write(writer =>
    {
        Header(writer, protocol, "hello");
        writer.WriteString("version", hello.Version);
        writer.WriteString("pawnIo", hello.PawnIoVersion);
        writer.WriteBoolean("pawnIoLoaded", hello.PawnIoLoaded);
        writer.WriteBoolean("elevated", hello.Elevated);
        if (hello.Error is not null)
        {
            writer.WriteString("error", hello.Error);
        }
    });

    public static string CatalogAnswer(RawCatalog catalog, int protocol = Version) => Write(writer =>
    {
        Header(writer, protocol, "catalog");
        writer.WriteNumber("catalogVersion", catalog.Version);
        writer.WriteStartArray("hardware");
        foreach (var hardware in catalog.Hardware)
        {
            writer.WriteStartObject();
            writer.WriteString("key", hardware.Key);
            writer.WriteString("name", hardware.Name);
            writer.WriteString("type", hardware.Type);
            writer.WriteString("parent", hardware.ParentKey);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("sensors");
        foreach (var sensor in catalog.Sensors)
        {
            writer.WriteStartObject();
            writer.WriteString("key", sensor.Key);
            writer.WriteString("hardware", sensor.HardwareKey);
            writer.WriteString("name", sensor.Name);
            writer.WriteString("type", sensor.Type);
            writer.WriteNumber("index", sensor.Index);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    });

    public static string ValuesAnswer(ServiceState state, int protocol = Version) => Write(writer =>
    {
        Header(writer, protocol, "values");
        writer.WriteNumber("catalogVersion", state.Catalog.Version);
        writer.WriteString("time", state.Time.ToString("O", CultureInfo.InvariantCulture));
        if (state.Hello.Error is not null)
        {
            writer.WriteString("error", state.Hello.Error);
        }

        writer.WriteStartObject("values");
        foreach (var (key, value) in state.Values)
        {
            if (double.IsFinite(value))
            {
                writer.WriteNumber(key, value);
            }
        }

        writer.WriteEndObject();
    });

    public static string Error(int protocol, string message) => Write(writer =>
    {
        Header(writer, protocol, "error");
        writer.WriteString("message", message);
    });

    /// <summary>The service's hello; another protocol (in the hello or as its "protocol" error) is a version mismatch.</summary>
    public static ServiceHello ParseHello(string? line)
    {
        using var document = Open(line, "hello");
        var root = document.RootElement;
        return new ServiceHello(Version, String(root, "version") ?? "", String(root, "pawnIo"),
            root.TryGetProperty("pawnIoLoaded", out var loaded) && loaded.ValueKind == JsonValueKind.True,
            root.TryGetProperty("elevated", out var elevated) && elevated.ValueKind == JsonValueKind.True, String(root, "error"));
    }

    public static RawCatalog ParseCatalog(string? line)
    {
        using var document = Open(line, "catalog");
        var root = document.RootElement;
        var hardware = new List<RawHardware>();
        var sensors = new List<RawSensor>();
        foreach (var item in Array(root, "hardware"))
        {
            if (String(item, "key") is { Length: > 0 } key && String(item, "type") is { } type)
            {
                hardware.Add(new RawHardware(key, String(item, "name") ?? key, type, String(item, "parent")));
            }
        }

        foreach (var item in Array(root, "sensors"))
        {
            if (String(item, "key") is { Length: > 0 } key && String(item, "hardware") is { } hardwareKey && String(item, "type") is { } type)
            {
                var index = item.TryGetProperty("index", out var indexElement) && indexElement.TryGetInt32(out var number) ? number : 0;
                sensors.Add(new RawSensor(key, hardwareKey, String(item, "name") ?? key, type, index));
            }
        }

        return new RawCatalog(hardware, sensors, CatalogVersionOf(root));
    }

    /// <summary>
    /// The values of a poll, the catalog version they belong to (another version than the client knows: discover again) and the service's error
    /// (null: it reads).
    /// </summary>
    public static (long CatalogVersion, Dictionary<string, double> Values, string? Error) ParseValues(string? line)
    {
        using var document = Open(line, "values");
        var root = document.RootElement;
        var values = new Dictionary<string, double>();
        if (root.TryGetProperty("values", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in items.EnumerateObject())
            {
                if (item.Value.ValueKind == JsonValueKind.Number && item.Value.TryGetDouble(out var value) && double.IsFinite(value))
                {
                    values[item.Name] = value;
                }
            }
        }

        return (CatalogVersionOf(root), values, String(root, "error"));
    }

    /// <summary>Parses an answer and checks its version and type (an "error" answer becomes the exception it means).</summary>
    private static JsonDocument Open(string? line, string expectedType)
    {
        if (line is null)
        {
            throw new SensorProtocolException("Der Sensordienst hat die Verbindung beendet.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException exception)
        {
            throw new SensorProtocolException($"Der Sensordienst antwortet unverständlich ({exception.Message}).");
        }

        var root = document.RootElement;
        var version = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("v", out var v) && v.TryGetInt32(out var number) ? number : -1;
        var type = root.ValueKind == JsonValueKind.Object ? String(root, "type") : null;
        if (version != Version || (type == "error" && String(root, "message") == "protocol"))
        {
            document.Dispose();
            throw new SensorProtocolException($"Der Sensordienst spricht Protokoll {version}, ThixSense {Version}.", isVersionMismatch: true, serverProtocol: version);
        }

        if (type != expectedType)
        {
            var message = type == "error" ? String(root, "message") : type;
            document.Dispose();
            throw new SensorProtocolException($"Der Sensordienst antwortet „{message}“ statt „{expectedType}“.");
        }

        return document;
    }

    private static long CatalogVersionOf(JsonElement root) =>
        root.TryGetProperty("catalogVersion", out var element) && element.TryGetInt64(out var version) ? version : 0;

    private static IEnumerable<JsonElement> Array(JsonElement root, string name) =>
        root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            : [];

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void Header(Utf8JsonWriter writer, int protocol, string type)
    {
        writer.WriteNumber("v", protocol);
        writer.WriteString("type", type);
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
