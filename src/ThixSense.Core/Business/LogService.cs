using System.Globalization;
using System.IO.Compression;
using System.Text;
using MatCloud.Contract;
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
/// (";" between the columns, decimal comma optional, UTF-8 with BOM, header "Zeit" + "&lt;Hardware&gt; – &lt;Sensor&gt; [Unit]" + "Zeit (UTC)", values in
/// the base unit); <see cref="Stop"/> gives the session its statistics (per sensor minimum, maximum, average), the sample count and – when the packed CSV
/// is small enough – the samples for the other devices. A file that reaches the size limit of the settings, or that cannot be written any more,
/// ends the log cleanly. List, change (name, note), delete, read back (<see cref="ReadSamples"/>, also a log of another computer) and export.
/// Files are read and written as streams: a log of gigabytes is never one string in memory.
/// </summary>
public static class LogService
{
    public const int MaxNameLength = 100;
    public const int MaxNoteLength = 2000;

    /// <summary>
    /// Packed samples up to this size may go to the cloud with the log (base64 of the gzip CSV). The whole record must fit
    /// <see cref="SyncContract.MaxDataLength"/> as well – base64 and the escaping of the JSON make the samples about 1.44 times longer – else the
    /// log goes without them ("nur auf &lt;Computer&gt;").
    /// </summary>
    public const int MaxSyncedSampleBytes = 1_300_000;

    /// <summary><see cref="ReadSamples"/> gives at most this many samples: a longer log is thinned evenly (every second, fourth … sample).</summary>
    public const int MaxReadSamples = 10_000;

    /// <summary>The first column: the local time of the logging computer (with milliseconds).</summary>
    internal const string TimeColumn = "Zeit";

    /// <summary>The last column: the same moment in UTC (exact across time zones and the change of summer time; older logs have none).</summary>
    internal const string UtcTimeColumn = "Zeit (UTC)";

    /// <summary>A CSV larger than this never packs small enough for the cloud: it is not even tried.</summary>
    private const long MaxPackedFileBytes = 32L * 1024 * 1024;

    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

    /// <summary>The time formats a CSV may carry: with milliseconds, and without them (logs of older versions).</summary>
    private static readonly string[] TimeFormats = [TimeFormat, "yyyy-MM-dd HH:mm:ss"];

    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private static readonly object Gate = new();
    private static RunningLog? _running;

    /// <summary>Raised when a log starts or stops (any thread): the running log, or null.</summary>
    public static event EventHandler<LogSession?>? RunningChanged;

    /// <summary>Tests: opens the stream a new log writes to (a stream that fails like a full disk); null: the file itself.</summary>
    internal static Func<string, Stream>? CreateFileForTests { get; set; }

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
    /// Starts a log of the sensors of the current snapshot (policy DisableLogging; one log at a time). The CSV goes into the folder of the settings;
    /// a folder that cannot be written is a <see cref="BusinessException"/> at the field "LogFolder".
    /// </summary>
    public static LogSession Start(LogOptions? options = null)
    {
        AccessPolicy.EnsureLoggingAllowed();
        options ??= new LogOptions();
        var name = options.Name.Trim();
        var note = options.Note.Trim();
        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(LogSession.Name));
        }

        if (note.Length > MaxNoteLength)
        {
            throw new BusinessException(F("Die Notiz ist zu lang (höchstens {0} Zeichen).", "The note is too long (at most {0} characters).", MaxNoteLength), nameof(LogSession.Note));
        }

        var settings = SettingsService.Get().Logging;
        var catalog = SensorHub.Current.Catalog;
        var sensors = (options.SensorKeys.Count > 0
                ? options.SensorKeys.Select(catalog.Find).OfType<SensorInfo>()
                : catalog.Sensors.Where(sensor => !SensorPreferenceService.Of(sensor.Key).IsHidden))
            .ToList();
        if (sensors.Count == 0)
        {
            throw new BusinessException(T("Es gibt keine Sensoren zum Protokollieren.", "There are no sensors to log."));
        }

        var interval = Math.Clamp(options.IntervalMs ?? settings.IntervalMs, SettingsService.MinLogIntervalMs, SettingsService.MaxLogIntervalMs);
        var decimalComma = options.DecimalComma ?? settings.DecimalComma;
        lock (Gate)
        {
            if (_running is not null)
            {
                throw new BusinessException(T("Es läuft schon ein Protokoll.", "A log is already running."));
            }

            var now = AppClock.Stamp();
            var logged = sensors.Select(sensor => Logged(sensor, catalog)).ToList();
            var (path, writer) = OpenFile(SettingsService.SensorLogFolder(), $"ThixSense_{Clean(AppInfo.MachineName)}_{AppClock.Now:yyyy-MM-dd_HH-mm-ss}",
                Header(logged));
            var session = new LogSession
            {
                CreateDate = now,
                UpdateDate = now,
                Name = name.Length > 0 ? name : IsGerman ? $"Protokoll {AppClock.Now:dd.MM.yyyy HH:mm}" : $"Log {AppClock.Now.ToString("g", SensorFormat.Culture)}",
                Note = note,
                ComputerId = ComputerService.ThisComputerId,
                ComputerName = AppInfo.MachineName,
                Start = now,
                IntervalMs = interval,
                Sensors = logged,
                FileName = path,
            };

            try
            {
                SenseStore.Save(session);
                SettingsService.UpdateLogFiles(files => new Dictionary<string, string>(files) { [session.Id.ToString("D")] = path });
            }
            catch
            {
                CloseQuietly(writer);
                throw;
            }

            _running = new RunningLog(session, sensors, writer, decimalComma, settings.MaxFileMegabytes * 1024L * 1024);
            SensorHub.Updated += OnSnapshot;
        }

        Log.Info($"Log started: {sensors.Count} sensors every {interval} ms");
        DataEvents.Raise(EntityKind.Log, Current?.Id);
        RunningChanged?.Invoke(null, Current);
        SyncService.Kick();
        return Current!;
    }

    /// <summary>
    /// Stops the running log: its statistics, sample count and (when small) samples are saved. Returns it, or null when none ran. Never throws: a
    /// file that cannot be closed or a record that cannot be saved is logged (the record is finished at the next start, <see cref="StartWithApp"/>),
    /// the log ends anyway.
    /// </summary>
    public static LogSession? Stop()
    {
        RunningLog running;
        lock (Gate)
        {
            if (_running is null)
            {
                return null;
            }

            running = _running;
            _running = null;
            SensorHub.Updated -= OnSnapshot;
        }

        // closing and packing happen outside the lock: the hub's next snapshot never waits for them
        CloseQuietly(running.Writer);
        var now = AppClock.Stamp();
        var stopped = WithSamples(running.Session with
        {
            End = now,
            UpdateDate = now,
            SampleCount = running.SampleCount,
            Sensors = WithStatistics(running.Session.Sensors, running.Stats),
        }, PackFile(running.Session.FileName));
        SaveQuietly(stopped);

        Log.Info($"Log stopped after {stopped.SampleCount} samples");
        DataEvents.Raise(EntityKind.Log, stopped.Id);
        RunningChanged?.Invoke(null, null);
        SyncService.Kick();
        return stopped;
    }

    /// <summary>Changes name and note of a log (the samples never change).</summary>
    public static LogSession Update(Guid id, string name, string note)
    {
        var session = Get(id) ?? throw new BusinessException(T("Dieses Protokoll gibt es nicht mehr.", "This log no longer exists."));
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), nameof(LogSession.Name));
        }

        if (name.Trim().Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(LogSession.Name));
        }

        if (note.Trim().Length > MaxNoteLength)
        {
            throw new BusinessException(F("Die Notiz ist zu lang (höchstens {0} Zeichen).", "The note is too long (at most {0} characters).", MaxNoteLength), nameof(LogSession.Note));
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
        var session = Get(id) ?? throw new BusinessException(T("Dieses Protokoll gibt es nicht mehr.", "This log no longer exists."));
        if (Current?.Id == id)
        {
            throw new BusinessException(T("Das Protokoll läuft noch – bitte erst stoppen.", "The log is still running – please stop it first."));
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

    /// <summary>
    /// The samples of a log: from its CSV file on this computer, else from the samples that came with it (empty: neither is there, or they cannot be
    /// read). At most <see cref="MaxReadSamples"/>: a longer log is thinned evenly. Reads line by line – call it off the UI thread for a large log.
    /// </summary>
    public static LogSamples ReadSamples(LogSession session)
    {
        try
        {
            using var stream = OpenCsv(session);
            if (stream is null)
            {
                return LogSamples.Empty;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return ParseCsv(reader, session);
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The samples of log {session.Id} could not be read: {exception.Message}");
            return LogSamples.Empty;
        }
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

    /// <summary>Copies the CSV of a log to <paramref name="targetPath"/> ("CSV exportieren"; UTF-8 with BOM, as a stream).</summary>
    public static void Export(LogSession session, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Path.IsPathFullyQualified(targetPath))
        {
            throw new BusinessException(T("Bitte einen vollständigen Dateipfad angeben.", "Please enter a full file path."), "ExportPath");
        }

        if (session.FileName.Length > 0 && string.Equals(Path.GetFullPath(targetPath), Path.GetFullPath(session.FileName), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Das ist die Datei des Protokolls selbst – bitte einen anderen Namen wählen.", "That is the log’s own file – please choose another name."), "ExportPath");
        }

        try
        {
            using var source = OpenCsv(session) ?? throw new BusinessException(F("Die Werte dieses Protokolls liegen nur auf {0}.", "The values of this log are only on {0}.", session.ComputerName));
            using var target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            CopyWithByteOrderMark(source, target);
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException)
        {
            throw new BusinessException(F("Die Werte dieses Protokolls lassen sich nicht lesen: {0}", "The values of this log cannot be read: {0}", exception.Message), "ExportPath");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("Die Datei konnte nicht geschrieben werden: {0}", "The file could not be written: {0}", exception.Message), "ExportPath");
        }
    }

    /// <summary>
    /// At the start of ThixSense: the logs of this computer that never got their end (the app, the computer or the session was ended hard) are
    /// finished from their file – end, sample count and statistics –; a log starts with the first snapshot that has sensors when the setting
    /// "beim Start protokollieren" is on.
    /// </summary>
    public static void StartWithApp()
    {
        var thisComputer = ComputerService.ThisComputerId;
        foreach (var open in List(computerId: thisComputer).Where(session => session.IsOpen && session.Id != Current?.Id))
        {
            SaveQuietly(Finish(open));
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

    /// <summary>The CSV text of samples (the header and one line per sample): sample data and tests.</summary>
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
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        return Pack(stream);
    }

    /// <summary>The session with the packed samples when the whole record fits the cloud's limit for one item, else without samples.</summary>
    internal static LogSession WithSamples(LogSession session, string? samples)
    {
        if (samples is null)
        {
            return session with { Samples = null };
        }

        var withSamples = session with { Samples = samples };
        return SenseStore.Serialize(withSamples).Length <= SyncContract.MaxDataLength ? withSamples : session with { Samples = null };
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
            try
            {
                running.Writer.WriteLine(Line(snapshot.Time, values, running.DecimalComma));
                running.Writer.Flush();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                Log.Warning($"The log could not be written ({exception.Message}): it ends");
                stop = true;
            }

            if (!stop)
            {
                running.SampleCount++;
                for (var index = 0; index < values.Count; index++)
                {
                    if (values[index] is { } value)
                    {
                        running.Stats[index] = running.Stats[index].Add(value);
                    }
                }

                stop = running.Writer.BaseStream.Length >= running.MaxBytes;
            }
        }

        if (stop)
        {
            Stop();
        }
    }

    /// <summary>Makes the folder, opens a new CSV in it and writes the header; a folder that cannot be written is an error at the field "LogFolder".</summary>
    private static (string Path, StreamWriter Writer) OpenFile(string folder, string name, string header)
    {
        string? path = null;
        StreamWriter? writer = null;
        try
        {
            Directory.CreateDirectory(folder);
            path = UniquePath(folder, name);
            var stream = CreateFileForTests?.Invoke(path) ?? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            // the same line ends on every system: a log goes from a Mac to a PC and back
            writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)) { NewLine = "\r\n" };
            writer.WriteLine(header);
            writer.Flush();
            return (path, writer);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            if (writer is not null)
            {
                CloseQuietly(writer);
                DeleteQuietly(path!);
            }

            throw new BusinessException(F("Der Protokollordner {0} ist nicht beschreibbar: {1}", "The log folder {0} is not writable: {1}", folder, exception.Message), "LogFolder");
        }
    }

    private static string Header(IReadOnlyList<LoggedSensor> sensors) =>
        string.Join(';', new[] { TimeColumn }
            .Concat(sensors.Select(sensor => Escape($"{sensor.Hardware} – {sensor.Name} [{CsvUnit(sensor.Kind)}]")))
            .Append(UtcTimeColumn));

    /// <summary>The unit in the header of the CSV (a file: the same words whatever the program speaks).</summary>
    private static string CsvUnit(SensorKind kind) => kind == SensorKind.Fan ? "U/min" : SensorFormat.Unit(kind, TemperatureUnit.Celsius);

    /// <summary>One sample: the local time with milliseconds, the values (an empty cell where a sensor gave none), the same moment in UTC.</summary>
    private static string Line(DateTimeOffset time, IReadOnlyList<double?> values, bool decimalComma)
    {
        var culture = decimalComma ? SensorFormat.German : CultureInfo.InvariantCulture;
        var line = new StringBuilder(time.ToLocalTime().ToString(TimeFormat, CultureInfo.InvariantCulture));
        foreach (var value in values)
        {
            line.Append(';');
            if (value is { } number && double.IsFinite(number))
            {
                line.Append(number.ToString("0.###", culture));
            }
        }

        return line.Append(';').Append(time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture)).ToString();
    }

    private static string Escape(string text) => text.Contains(';') || text.Contains('"') ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;

    // ---- Reading ----------------------------------------------------------------------------------------------------------

    /// <summary>The CSV of a log as a stream: its file on this computer, else its packed samples unpacked (null: neither is there).</summary>
    private static Stream? OpenCsv(LogSession session)
    {
        if (session.FileName.Length > 0 && File.Exists(session.FileName))
        {
            return new FileStream(session.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        return session.Samples is null ? null : new GZipStream(new MemoryStream(Convert.FromBase64String(session.Samples)), CompressionMode.Decompress);
    }

    /// <summary>The samples for the chart, line by line; when there are more than <see cref="MaxReadSamples"/>, every second one is dropped (again).</summary>
    private static LogSamples ParseCsv(TextReader reader, LogSession session)
    {
        var times = new List<DateTimeOffset>();
        var series = session.Sensors.Select(_ => new List<double>()).ToList();
        var values = new double[series.Count];
        long index = 0;
        long stride = 1;
        foreach (var sample in ReadCsvSamples(reader, session))
        {
            if (index++ % stride != 0)
            {
                continue;
            }

            ReadValues(sample.Line, values);
            times.Add(sample.Time);
            for (var sensor = 0; sensor < series.Count; sensor++)
            {
                series[sensor].Add(values[sensor]);
            }

            if (times.Count <= MaxReadSamples)
            {
                continue;
            }

            KeepEverySecond(times);
            series.ForEach(KeepEverySecond);
            stride *= 2;
        }

        return new LogSamples(times, session.Sensors.Select((sensor, position) => new LogSeries(sensor, series[position])).ToList());
    }

    /// <summary>
    /// The sample lines of a CSV with their time: from the last column "Zeit (UTC)", or – a log of an older version without it – from the local
    /// time with the offset this computer had at the log's start.
    /// </summary>
    private static IEnumerable<CsvSample> ReadCsvSamples(TextReader reader, LogSession session)
    {
        if (reader.ReadLine() is not { } header)
        {
            yield break;
        }

        var hasUtc = header.EndsWith(";" + UtcTimeColumn, StringComparison.Ordinal);
        var offset = session.Start.ToLocalTime().Offset;
        while (reader.ReadLine() is { } line)
        {
            if (TryReadTime(line, hasUtc, offset) is { } time)
            {
                yield return new CsvSample(time, line);
            }
        }
    }

    private static DateTimeOffset? TryReadTime(string line, bool hasUtc, TimeSpan offset)
    {
        var text = line.AsSpan();
        var first = text.IndexOf(';');
        var localCell = first < 0 ? text : text[..first];
        if (!DateTime.TryParseExact(localCell, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return null;
        }

        var last = text.LastIndexOf(';');
        if (!hasUtc || last <= first)
        {
            return new DateTimeOffset(local, offset);
        }

        return DateTime.TryParseExact(text[(last + 1)..], TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var utc)
            ? new DateTimeOffset(utc, TimeSpan.Zero)
            : new DateTimeOffset(local, offset);
    }

    /// <summary>The values of one sample line – the cells after the time (NaN for an empty or unreadable cell).</summary>
    private static void ReadValues(ReadOnlySpan<char> line, Span<double> values)
    {
        values.Fill(double.NaN);
        for (var column = 0; column <= values.Length; column++)
        {
            var end = line.IndexOf(';');
            if (column > 0)
            {
                values[column - 1] = ParseNumber(end < 0 ? line : line[..end]);
            }

            if (end < 0)
            {
                return;
            }

            line = line[(end + 1)..];
        }
    }

    /// <summary>"65,3" (decimal comma) or "65.3"; the values are written without thousands separators.</summary>
    private static double ParseNumber(ReadOnlySpan<char> text)
    {
        var culture = text.Contains(',') ? SensorFormat.German : CultureInfo.InvariantCulture;
        return double.TryParse(text, NumberStyles.Float, culture, out var value) ? value : double.NaN;
    }

    private static void KeepEverySecond<T>(List<T> list)
    {
        var kept = (list.Count + 1) / 2;
        for (var index = 1; index < kept; index++)
        {
            list[index] = list[2 * index];
        }

        list.RemoveRange(kept, list.Count - kept);
    }

    /// <summary>Copies a CSV and makes sure the copy starts with the UTF-8 byte order mark (packed samples may come without it).</summary>
    private static void CopyWithByteOrderMark(Stream source, Stream target)
    {
        var start = new byte[ByteOrderMark.Length];
        var read = source.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        target.Write(ByteOrderMark);
        if (!start.AsSpan(0, read).SequenceEqual(ByteOrderMark))
        {
            target.Write(start, 0, read);
        }

        source.CopyTo(target);
    }

    // ---- Finishing ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A log that never got its end: end (its last sample, else when its file was last written, else its start), sample count and statistics from
    /// its file, and its samples for the cloud.
    /// </summary>
    private static LogSession Finish(LogSession open)
    {
        var stats = new SensorStats[open.Sensors.Count];
        var values = new double[stats.Length];
        long count = 0;
        DateTimeOffset? last = null;
        try
        {
            using var stream = open.FileName.Length > 0 && File.Exists(open.FileName)
                ? new FileStream(open.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : null;
            if (stream is not null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                foreach (var sample in ReadCsvSamples(reader, open))
                {
                    ReadValues(sample.Line, values);
                    for (var index = 0; index < stats.Length; index++)
                    {
                        if (double.IsFinite(values[index]))
                        {
                            stats[index] = stats[index].Add(values[index]);
                        }
                    }

                    count++;
                    last = sample.Time;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The file of the open log {open.Id} could not be read: {exception.Message}");
        }

        var end = last ?? (open.FileName.Length > 0 && File.Exists(open.FileName) ? new DateTimeOffset(File.GetLastWriteTimeUtc(open.FileName)) : open.Start);
        Log.Info($"The open log {open.Id} ends with {count} samples (ThixSense was ended without stopping it)");
        return WithSamples(open with
        {
            End = end,
            UpdateDate = AppClock.Stamp(),
            SampleCount = count,
            Sensors = WithStatistics(open.Sensors, stats),
        }, PackFile(open.FileName));
    }

    private static IReadOnlyList<LoggedSensor> WithStatistics(IReadOnlyList<LoggedSensor> sensors, IReadOnlyList<SensorStats> stats) =>
        sensors.Select((sensor, index) => sensor with
        {
            Minimum = Finite(stats[index].Minimum),
            Maximum = Finite(stats[index].Maximum),
            Average = Finite(stats[index].Average),
        }).ToList();

    // ---- Plumbing ---------------------------------------------------------------------------------------------------------

    /// <summary>The CSV file packed for the cloud (null: not there, too large, or not readable). Streams and stops as soon as it is too large.</summary>
    private static string? PackFile(string fileName)
    {
        if (fileName.Length == 0 || !File.Exists(fileName))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Length > MaxPackedFileBytes ? null : Pack(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The log {Path.GetFileName(fileName)} could not be packed: {exception.Message}");
            return null;
        }
    }

    /// <summary>The gzip of a stream as base64; null as soon as the packed bytes pass <see cref="MaxSyncedSampleBytes"/>.</summary>
    private static string? Pack(Stream csv)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var buffer = new byte[81_920];
            int read;
            while ((read = csv.Read(buffer)) > 0)
            {
                gzip.Write(buffer, 0, read);
                if (packed.Length > MaxSyncedSampleBytes)
                {
                    return null;
                }
            }
        }

        return packed.Length <= MaxSyncedSampleBytes ? Convert.ToBase64String(packed.GetBuffer(), 0, (int)packed.Length) : null;
    }

    private static void CloseQuietly(StreamWriter writer)
    {
        try
        {
            writer.Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // a full disk or a folder that is gone: the bytes still buffered are lost, the file keeps what was written
            Log.Warning($"The log file could not be closed cleanly: {exception.Message}");
        }
    }

    /// <summary>Saves a finished log; when even that fails (a full disk) it stays open in the store and <see cref="StartWithApp"/> finishes it.</summary>
    private static void SaveQuietly(LogSession session)
    {
        try
        {
            SenseStore.Save(session);
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The log {session.Id} could not be saved: {exception.Message}");
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The empty log file {Path.GetFileName(path)} could not be removed: {exception.Message}");
        }
    }

    private static LoggedSensor Logged(SensorInfo sensor, SensorCatalog catalog) =>
        new(sensor.Key, SensorPreferenceService.DisplayName(sensor), catalog.FindHardware(sensor.HardwareKey)?.Name ?? "", sensor.Kind, 0, 0, 0);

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

    /// <summary>One sample line of a log's CSV with its time.</summary>
    private readonly record struct CsvSample(DateTimeOffset Time, string Line);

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
