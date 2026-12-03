using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Sensors;

/// <summary>
/// "ThixSense.exe --sensors-report &lt;file&gt;" (no window): the platform source of this computer – its status, the catalog with roles and the
/// values after two polls a second apart, how long discovery and a poll took – followed by the system report. For the owner on his computers (also
/// the Mac: it reads whatever <see cref="SensorSources.Create"/> gives there) and for checking a published, trimmed program. The summary follows
/// as text and as JSON (everything it holds).
/// "--service-pid &lt;id&gt;" (Windows, development) trusts the pipe of that process – the console host of "--sensor-service --console".
/// </summary>
public static class SensorsReport
{
    public const string Argument = "--sensors-report";

    public const string ServicePidArgument = "--service-pid";

    /// <summary>Writes the report; exit code 0 when the source found sensors, 1 when it found none, 2 when the file could not be written.</summary>
    public static int Write(IReadOnlyList<string> args)
    {
        var index = args.ToList().IndexOf(Argument);
        var file = index >= 0 && index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
            ? args[index + 1]
            : Path.Combine(Environment.CurrentDirectory, "thixsense-sensors.txt");
        var pidIndex = args.ToList().IndexOf(ServicePidArgument);
        int? servicePid = pidIndex >= 0 && pidIndex + 1 < args.Count && int.TryParse(args[pidIndex + 1], CultureInfo.InvariantCulture, out var pid) ? pid : null;

        string text;
        int found;
        try
        {
            using var source = servicePid is not null && OperatingSystem.IsWindows()
                ? Windows.WindowsSensors.CreatePlatformSource(servicePid)
                : SensorSources.Create(demo: SensorSources.IsDemoRequested(args));
            (text, found) = Build(source, polls: 2, TimeSpan.FromSeconds(1));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            text = $"Die Sensorquelle ist ausgefallen: {exception}{Environment.NewLine}";
            found = 0;
        }

        try
        {
            var summary = SystemInfoService.Get();
            text += Environment.NewLine + SystemInfoService.Report(summary) + Environment.NewLine + "Zusammenfassung (JSON):" + Environment.NewLine
                    + JsonSerializer.Serialize(summary, new JsonSerializerOptions(SenseStore.Json) { WriteIndented = true }) + Environment.NewLine;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            text += $"{Environment.NewLine}Der Systembericht ist ausgefallen: {exception}{Environment.NewLine}";
        }

        try
        {
            File.WriteAllText(file, text, new UTF8Encoding(true));
            return found > 0 ? 0 : 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error($"The sensors report {file} could not be written", exception);
            return 2;
        }
    }

    /// <summary>The report of one source: discovers, polls <paramref name="polls"/> times <paramref name="interval"/> apart, describes everything.</summary>
    public static (string Text, int SensorCount) Build(ISensorSource source, int polls, TimeSpan interval)
    {
        var text = new StringBuilder();
        text.AppendLine($"ThixSense {AppInfo.Version} – Sensorbericht {DateTime.Now:dd.MM.yyyy HH:mm:ss} – {AppInfo.PlatformName}, {Environment.OSVersion}");
        text.AppendLine($"Administratorrechte: {(ElevationService.IsElevated ? "ja" : "nein")}");

        var watch = Stopwatch.StartNew();
        var catalog = source.Discover();
        text.AppendLine($"Erkennung: {watch.ElapsedMilliseconds} ms");
        var values = new Dictionary<string, double>();
        for (var poll = 0; poll < polls; poll++)
        {
            if (poll > 0)
            {
                Thread.Sleep(interval);
            }

            values.Clear();
            watch.Restart();
            if (!source.Poll(values))
            {
                catalog = source.Discover();
                values.Clear();
                source.Poll(values);
                text.AppendLine($"Abfrage {poll + 1}: Hardware geändert – neu erkannt");
            }

            text.AppendLine($"Abfrage {poll + 1}: {watch.Elapsed.TotalMilliseconds:0.0} ms, {values.Count} Werte");
        }

        var status = source.Status;
        text.AppendLine($"Quelle: {status.SourceName} – {status.State} – {status.Message}");
        if (status.Hint is { } hint)
        {
            text.AppendLine($"Hinweis: {hint}");
        }

        var withValue = catalog.Sensors.Count(sensor => values.ContainsKey(sensor.Key));
        text.AppendLine($"Hardware: {catalog.Hardware.Count}, Sensoren: {catalog.Sensors.Count} (mit Wert: {withValue})");
        text.AppendLine();
        text.AppendLine("Rollen:");
        foreach (var role in Enum.GetValues<SensorRole>().Where(role => role != SensorRole.None))
        {
            var sensor = catalog.FindRole(role);
            text.AppendLine(sensor is null
                ? $"  {role,-24} –"
                : $"  {role,-24} {Describe(catalog, sensor)} = {ValueOf(sensor, values)}");
        }

        foreach (var hardware in catalog.Hardware)
        {
            text.AppendLine();
            var parent = hardware.ParentKey is null ? "" : $" (auf {hardware.ParentKey})";
            text.AppendLine($"[{SensorFormat.HardwareKindName(hardware.Kind)}] {hardware.Name}  {hardware.Key}{parent}");
            foreach (var sensor in catalog.SensorsOf(hardware.Key))
            {
                var role = sensor.Role == SensorRole.None ? "" : $"  <{sensor.Role}>";
                text.AppendLine($"  {SensorFormat.KindName(sensor.Kind),-12} {sensor.Name,-34} {ValueOf(sensor, values),14}  {sensor.Key}{role}");
            }
        }

        return (text.ToString(), catalog.Sensors.Count);
    }

    private static string Describe(SensorCatalog catalog, SensorInfo sensor) =>
        $"{catalog.FindHardware(sensor.HardwareKey)?.Name} › {sensor.Name} ({sensor.Key})";

    private static string ValueOf(SensorInfo sensor, IReadOnlyDictionary<string, double> values) =>
        values.TryGetValue(sensor.Key, out var value) ? SensorFormat.Value(sensor, value) : "–";
}
