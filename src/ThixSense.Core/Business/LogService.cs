using System.Globalization;
using System.IO.Compression;
using System.Text;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>What a new log records (null: the settings of <see cref="AppSettings.Logging"/>).</summary>
public sealed record LogOptions
{
    /// <summary>Empty: "Protokoll 30.11.2026 14:32".</summary>
    public string Name { get; init; } = "";

    public string Note { get; init; } = "";

    /// <summary>The sensors to record (empty: every sensor of the catalog that is not hidden).</summary>
    public IReadOnlyList<string> SensorKeys { get; init; } = [];

    public int? IntervalMs { get; init; }

    public bool? DecimalComma { get; init; }
}

/// <summary>The values of one sensor in a log (NaN where a sample has none).</summary>
public sealed record LogSeries(LoggedSensor Sensor, IReadOnlyList<double> Values);

/// <summary>The samples of a log read back: the times and a series per sensor (the chart of the log).</summary>
public sealed record LogSamples(IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<LogSeries> Series)
{
    public static LogSamples Empty { get; } = new([], []);
}

/// <summary>
/// The logs (<see cref="LogSession"/>, synced in "logs"): <see cref="Start"/> records the chosen sensors at its own interval into a CSV file
/// (";" between the columns, decimal comma optional, UTF-8 with BOM, header "Zeit" + "&lt;Hardware&gt; – &lt;Sensor&gt; [Unit]", values in the base
/// unit); <see cref="Stop"/> gives the session its statistics (per sensor minimum, maximum, average), the sample count and – when the packed CSV is
/// small enough – the samples for the other devices. A file that reaches the size limit of the settings ends the log cleanly. List, change
/// (name, note), delete, read back (<see cref="ReadSamples"/>, also a log of another computer) and export.
/// </summary>
public static class LogService
{
    public const int MaxNameLength = 100;
    public const int MaxNoteLength = 2000;

    /// <summary>Packed samples up to this size go to the cloud with the log (base64 of the gzip CSV).</summary>
    public const int MaxSyncedSampleBytes = 1_500_000;

    private static readonly object Gate = new();
    private static RunningLog? _running;

    /// <summary>Raised when a log starts or stops (any thread): the running log, or null.</summary>
    public static event EventHandler<LogSession?>? RunningChanged;

    public static bool IsRunning => _running is not null;

    /// <summary>The running log (with its sample count so far), or null.</summary>
    public static LogSession? Current
    {
        get
        {
            lock (Gate)
            {
                return _running is { } running ? running.Session with { SampleCount = running.SampleCount } : null;
            }
        }
    }

    /// <summary>The logs, newest first; <paramref name="search"/> in name, note and computer; <paramref name="computerId"/> only those of one computer.</summary>
    public static IReadOnlyList<LogSession> List(string? search = null, Guid? computerId = null)
    {
        var files = SettingsService.Get().LogFiles;
        return SenseStore.Load<LogSession>()
            .Select(session => WithFile(session, files))
            .Where(session => computerId is null || session.ComputerId == computerId)
            .Where(session => string.IsNullOrWhiteSpace(search) || Matches(session, search.Trim()))
            .OrderByDescending(session => session.Start)
            .ToList();
    }

    public static LogSession? Get(Guid id) => SenseStore.Find<LogSession>(id) is { } session ? WithFile(session, SettingsService.Get().LogFiles) : null;

    /// <summary>
    /// Starts a log of the sensors of the current snapshot (policy DisableLogging; one log at a time). The CSV goes into the folder of the settings.
    /// </summary>
    public static LogSession Start(LogOptions? options = null)
    {
        AccessPolicy.EnsureLoggingAllowed();
        options ??= new LogOptions();
        var settings = SettingsService.Get().Logging;
        var catalog = SensorHub.Current.Catalog;
        var sensors = (options.SensorKeys.Count > 0
                ? options.SensorKeys.Select(catalog.Find).OfType<SensorInfo>()
                : catalog.Sensors.Where(sensor => !SensorPreferenceService.Of(sensor.Key).IsHidden))
            .ToList();
        if (sensors.Count == 0)
        {
            throw new BusinessException("Es gibt keine Sensoren zum Protokollieren.");
        }

        var interval = Math.Clamp(options.IntervalMs ?? settings.IntervalMs, SettingsService.MinLogIntervalMs, SettingsService.MaxLogIntervalMs);
        var decimalComma = options.DecimalComma ?? settings.DecimalComma;
        if (options.Name.Trim().Length > MaxNameLength)
        {
            throw new BusinessException($"Der Name ist zu lang (höchstens {MaxNameLength} Zeichen).", nameof(LogSession.Name));
        }

        lock (Gate)
        {
            if (_running is not null)
            {
                throw new BusinessException("Es läuft schon ein Protokoll.");
            }

            var now = AppClock.Stamp();
            var folder = SettingsService.SensorLogFolder();
            Directory.CreateDirectory(folder);
            var path = UniquePath(folder, $"ThixSense_{Clean(AppInfo.MachineName)}_{AppClock.Now:yyyy-MM-dd_HH-mm-ss}");
            var session = new LogSession
            {
                CreateDate = now,
                UpdateDate = now,
                Name = options.Name.Trim().Length > 0 ? options.Name.Trim() : $"Protokoll {AppClock.Now:dd.MM.yyyy HH:mm}",
                Note = options.Note.Trim(),
                ComputerId = ComputerService.ThisComputerId,
                ComputerName = AppInfo.MachineName,
                Start = now,
                IntervalMs = interval,
                Sensors = sensors.Select(sensor => Logged(sensor, catalog, new SensorStats())).ToList(),
                FileName = path,
            };

            var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            writer.WriteLine(Header(session.Sensors));
            writer.Flush();
            _running = new RunningLog(session, sensors, writer, decimalComma, settings.MaxFileMegabytes * 1024L * 1024);
            SensorHub.Updated += OnSnapshot;
            SenseStore.Save(session);
            SettingsService.UpdateLogFiles(files => new Dictionary<string, string>(files) { [session.Id.ToString("D")] = path });
        }

        Log.Info($"Log started: {sensors.Count} sensors every {interval} ms");
        DataEvents.Raise(EntityKind.Log, Current?.Id);
        RunningChanged?.Invoke(null, Current);
        SyncService.Kick();
        return Current!;
    }

    /// <summary>Stops the running log: its statistics, sample count and (when small) samples are saved. Returns it, or null when none ran.</summary>
    public static LogSession? Stop()
    {
        LogSession stopped;
        lock (Gate)
        {
            if (_running is not { } running)
            {
                return null;
            }

            SensorHub.Updated -= OnSnapshot;
            running.Writer.Dispose();
            _running = null;
            stopped = running.Session with
            {
                End = AppClock.Stamp(),
                UpdateDate = AppClock.Stamp(),
                SampleCount = running.SampleCount,
                Sensors = running.Session.Sensors.Select((sensor, index) => sensor with
                {
                    Minimum = Finite(running.Stats[index].Minimum),
                    Maximum = Finite(running.Stats[index].Maximum),
                    Average = Finite(running.Stats[index].Average),
                }).ToList(),
                Samples = PackForCloud(running.Session.FileName),
            };
            SenseStore.Save(stopped);
        }

        Log.Info($"Log stopped after {stopped.SampleCount} samples");
        DataEvents.Raise(EntityKind.Log, stopped.Id);
        RunningChanged?.Invoke(null, null);
        SyncService.Kick();
        return stopped;
    }

    /// <summary>Changes name and note of a log (the samples never change).</summary>
    public static LogSession Update(Guid id, string name, string note)
    {
        var session = Get(id) ?? throw new BusinessException("Dieses Protokoll gibt es nicht mehr.");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BusinessException("Bitte einen Namen angeben.", nameof(LogSession.Name));
        }

        if (name.Trim().Length > MaxNameLength)
        {
            throw new BusinessException($"Der Name ist zu lang (höchstens {MaxNameLength} Zeichen).", nameof(LogSession.Name));
        }

        if (note.Length > MaxNoteLength)
        {
            throw new BusinessException($"Die Notiz ist zu lang (höchstens {MaxNoteLength} Zeichen).", nameof(LogSession.Note));
        }

        var changed = session with { Name = name.Trim(), Note = note.Trim(), UpdateDate = AppClock.Stamp() };
        SenseStore.Save(changed);
        lock (Gate)
        {
            if (_running is { } running && running.Session.Id == id)
            {
                running.Session = running.Session with { Name = changed.Name, Note = changed.Note };
            }
        }

        DataEvents.Raise(EntityKind.Log, id);
        SyncService.Kick();
        return changed;
    }

    /// <summary>Deletes a log everywhere, and its CSV file on this computer. A running log has to be stopped first.</summary>
    public static void Delete(Guid id)
    {
        var session = Get(id) ?? throw new BusinessException("Dieses Protokoll gibt es nicht mehr.");
        if (Current?.Id == id)
        {
            throw new BusinessException("Das Protokoll läuft noch – bitte erst stoppen.");
        }

        if (session.FileName.Length > 0 && File.Exists(session.FileName))
        {
            File.Delete(session.FileName);
        }

        ForgetFile(id);
        SenseStore.Delete(EntityKind.Log, id, AppClock.Stamp(), keepTombstone: true);
        DataEvents.Raise(EntityKind.Log, id);
        SyncService.Kick();
    }

    /// <summary>The samples of a log: from its CSV file on this computer, else from the samples that came with it (empty: neither is there).</summary>
    public static LogSamples ReadSamples(LogSession session)
    {
        var csv = ReadCsv(session);
        return csv is null ? LogSamples.Empty : ParseCsv(csv, session);
    }

    /// <summary>The folder of the logs, made when it is not there yet ("Ordner öffnen").</summary>
    public static string EnsureFolder()
    {
        var folder = SettingsService.SensorLogFolder();
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Whether the samples of a log can be read on this computer (its file is here, or its samples came with it).</summary>
    public static bool HasSamples(LogSession session) => (session.FileName.Length > 0 && File.Exists(session.FileName)) || session.Samples is not null;

    /// <summary>Writes the CSV of a log to <paramref name="targetPath"/> ("CSV exportieren").</summary>
    public static void Export(LogSession session, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Path.IsPathFullyQualified(targetPath))
        {
            throw new BusinessException("Bitte einen vollständigen Dateipfad angeben.", "ExportPath");
        }

        var csv = ReadCsv(session) ?? throw new BusinessException($"Die Werte dieses Protokolls liegen nur auf {session.ComputerName}.");
        try
        {
            File.WriteAllText(targetPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException($"Die Datei konnte nicht geschrieben werden: {exception.Message}", "ExportPath");
        }
    }

    /// <summary>
    /// At the start of ThixSense: the logs of this computer that never got their end (the app was ended hard) end now; a log starts with the
    /// first snapshot that has sensors when the setting "beim Start protokollieren" is on.
    /// </summary>
    public static void StartWithApp()
    {
        var thisComputer = ComputerService.ThisComputerId;
        foreach (var open in List(computerId: thisComputer).Where(session => session.IsOpen && session.Id != Current?.Id))
        {
            var end = open.FileName.Length > 0 && File.Exists(open.FileName) ? new DateTimeOffset(File.GetLastWriteTimeUtc(open.FileName)) : open.Start;
            SenseStore.Save(open with { End = end, UpdateDate = AppClock.Stamp(), Samples = PackForCloud(open.FileName) });
        }

        if (!SettingsService.Get().Logging.StartAtLaunch || AccessPolicy.IsLoggingDisabled)
        {
            return;
        }

        void StartOnce(object? sender, SensorSnapshot snapshot)
        {
            if (snapshot.Catalog.Sensors.Count == 0)
            {
                return;
            }

            SensorHub.Updated -= StartOnce;
            try
            {
                Start();
            }
            catch (BusinessException exception)
            {
                Log.Warning($"The log at the start could not begin: {exception.Message}");
            }
        }

        SensorHub.Updated += StartOnce;
    }

    /// <summary>A log deleted elsewhere: this computer forgets where its file was (the file itself stays).</summary>
    internal static void ForgetFile(Guid id)
    {
        var key = id.ToString("D");
        if (!SettingsService.Get().LogFiles.ContainsKey(key))
        {
            return;
        }

        SettingsService.UpdateLogFiles(files =>
        {
            var copy = new Dictionary<string, string>(files);
            copy.Remove(key);
            return copy;
        });
    }

    /// <summary>The CSV text of samples (the header and one line per sample): the writer of a running log, sample data and tests.</summary>
    internal static string BuildCsv(IReadOnlyList<LoggedSensor> sensors, IEnumerable<(DateTimeOffset Time, IReadOnlyList<double?> Values)> samples, bool decimalComma)
    {
        var text = new StringBuilder(Header(sensors)).Append("\r\n");
        foreach (var (time, values) in samples)
        {
            text.Append(Line(time, values, decimalComma)).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>The gzip of a CSV as base64 (null: larger than <see cref="MaxSyncedSampleBytes"/>).</summary>
    internal static string? Pack(string csv)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(csv));
        }

        return packed.Length <= MaxSyncedSampleBytes ? Convert.ToBase64String(packed.ToArray()) : null;
    }

    // ---- Writing ----------------------------------------------------------------------------------------------------------

    private static void OnSnapshot(object? sender, SensorSnapshot snapshot)
    {
        var stop = false;
        lock (Gate)
        {
            if (_running is not { } running || snapshot.Time - running.LastSample < TimeSpan.FromMilliseconds(running.Session.IntervalMs * 0.9))
            {
                return;
            }

            running.LastSample = snapshot.Time;
            var values = running.Sensors.Select(sensor => snapshot.ValueOf(sensor.Key)).ToList();
            for (var index = 0; index < values.Count; index++)
            {
                if (values[index] is { } value)
                {
                    running.Stats[index] = running.Stats[index].Add(value);
                }
            }

            try
            {
                running.Writer.WriteLine(Line(snapshot.Time, values, running.DecimalComma));
                running.Writer.Flush();
                running.SampleCount++;
                stop = running.Writer.BaseStream.Length >= running.MaxBytes;
            }
            catch (IOException exception)
            {
                Log.Warning($"The log could not be written ({exception.Message}): it ends");
                stop = true;
            }
        }

        if (stop)
        {
            Stop();
        }
    }

    private static string Header(IReadOnlyList<LoggedSensor> sensors) =>
        string.Join(';', new[] { "Zeit" }.Concat(sensors.Select(sensor =>
            Escape($"{sensor.Hardware} – {sensor.Name} [{SensorFormat.Unit(sensor.Kind, TemperatureUnit.Celsius)}]"))));

    private static string Line(DateTimeOffset time, IReadOnlyList<double?> values, bool decimalComma)
    {
        var culture = decimalComma ? SensorFormat.German : CultureInfo.InvariantCulture;
        var line = new StringBuilder(time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        foreach (var value in values)
        {
            line.Append(';');
            if (value is { } number && double.IsFinite(number))
            {
                line.Append(number.ToString("0.###", culture));
            }
        }

        return line.ToString();
    }

    private static string Escape(string text) => text.Contains(';') || text.Contains('"') ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;

    // ---- Reading ----------------------------------------------------------------------------------------------------------

    private static string? ReadCsv(LogSession session)
    {
        if (session.FileName.Length > 0 && File.Exists(session.FileName))
        {
            using var stream = new FileStream(session.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        if (session.Samples is null)
        {
            return null;
        }

        try
        {
            using var packed = new MemoryStream(Convert.FromBase64String(session.Samples));
            using var gzip = new GZipStream(packed, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException)
        {
            Log.Warning($"The samples of log {session.Id} could not be read: {exception.Message}");
            return null;
        }
    }

    private static LogSamples ParseCsv(string csv, LogSession session)
    {
        var lines = csv.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).Skip(1);
        var times = new List<DateTimeOffset>();
        var series = session.Sensors.Select(_ => new List<double>()).ToList();
        foreach (var line in lines)
        {
            var cells = line.Split(';');
            if (!DateTime.TryParseExact(cells[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                continue;
            }

            times.Add(new DateTimeOffset(time, session.Start.ToLocalTime().Offset));
            for (var index = 0; index < series.Count; index++)
            {
                var cell = index + 1 < cells.Length ? cells[index + 1].Replace(',', '.') : "";
                series[index].Add(double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN);
            }
        }

        return new LogSamples(times, session.Sensors.Select((sensor, index) => new LogSeries(sensor, series[index])).ToList());
    }

    // ---- Plumbing ---------------------------------------------------------------------------------------------------------

    private static string? PackForCloud(string fileName)
    {
        if (fileName.Length == 0 || !File.Exists(fileName) || new FileInfo(fileName).Length > 64L * 1024 * 1024)
        {
            return null;
        }

        using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Pack(reader.ReadToEnd());
    }

    private static LoggedSensor Logged(SensorInfo sensor, SensorCatalog catalog, SensorStats stats) =>
        new(sensor.Key, SensorPreferenceService.DisplayName(sensor), catalog.FindHardware(sensor.HardwareKey)?.Name ?? "", sensor.Kind,
            Finite(stats.Minimum), Finite(stats.Maximum), Finite(stats.Average));

    private static LogSession WithFile(LogSession session, IReadOnlyDictionary<string, string> files) =>
        files.TryGetValue(session.Id.ToString("D"), out var path) ? session with { FileName = path } : session;

    private static bool Matches(LogSession session, string search) =>
        session.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || session.Note.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || session.ComputerName.Contains(search, StringComparison.CurrentCultureIgnoreCase);

    private static double Finite(double value) => double.IsFinite(value) ? Math.Round(value, 3) : 0;

    private static string Clean(string name) => string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) || character == ' ' ? '-' : character));

    private static string UniquePath(string folder, string name)
    {
        var path = Path.Combine(folder, name + ".csv");
        for (var number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(folder, $"{name}-{number}.csv");
        }

        return path;
    }

    /// <summary>The log being written: its session, the sensors, the open file and the statistics so far.</summary>
    private sealed class RunningLog(LogSession session, IReadOnlyList<SensorInfo> sensors, StreamWriter writer, bool decimalComma, long maxBytes)
    {
        public LogSession Session { get; set; } = session;

        public IReadOnlyList<SensorInfo> Sensors { get; } = sensors;

        public StreamWriter Writer { get; } = writer;

        public bool DecimalComma { get; } = decimalComma;

        public long MaxBytes { get; } = maxBytes;

        public SensorStats[] Stats { get; } = new SensorStats[sensors.Count];

        public long SampleCount { get; set; }

        public DateTimeOffset LastSample { get; set; } = DateTimeOffset.MinValue;
    }
}
