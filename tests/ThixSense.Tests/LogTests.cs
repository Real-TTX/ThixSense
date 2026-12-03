using System.Globalization;
using System.Text;
using MatCloud.Contract;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Tests;

/// <summary>
/// The logs beyond the everyday path of <see cref="CoreTests"/>: a file that cannot be written any more, a log ended hard, times across time zones
/// and with milliseconds, logs too long for one string or too large for the cloud, and the checks of what the form sends at the start.
/// </summary>
public sealed class LogTests : IDisposable
{
    private const string Key = "demo/cpu/temperature/package";

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    private static readonly LoggedSensor[] OneSensor = [new("k", "CPU", "AMD", SensorKind.Temperature, 0, 0, 0)];

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void A_log_whose_file_cannot_be_written_any_more_ends_and_is_saved()
    {
        _data.UseDemo(ticks: 1, start: Start);
        FullDiskStream? file = null;
        LogService.CreateFileForTests = path => file = new FullDiskStream(path);
        var changes = new List<LogSession?>();
        void OnChanged(object? sender, LogSession? session) => changes.Add(session);
        LogService.RunningChanged += OnChanged;
        try
        {
            var started = LogService.Start(new LogOptions { SensorKeys = [Key], IntervalMs = 1000 });
            Tick(1);
            Tick(2);

            // the disk is full: the next sample fails, and the log ends although even closing its file fails
            file!.IsFull = true;
            Tick(3);
            Assert.False(LogService.IsRunning);
            Assert.Null(LogService.Current);
            Assert.Null(changes[^1]);
            var saved = LogService.Get(started.Id)!;
            Assert.Equal(Start.AddSeconds(3), saved.End);
            Assert.Equal(2, saved.SampleCount);
            Assert.Null(LogService.Stop());
        }
        finally
        {
            LogService.RunningChanged -= OnChanged;
        }
    }

    [Fact]
    public void A_log_ended_hard_gets_its_end_sample_count_and_statistics_from_its_file()
    {
        _data.UseDemo(ticks: 1, start: Start);
        var started = LogService.Start(new LogOptions { SensorKeys = [Key], IntervalMs = 1000 });
        var temperatures = new List<double>();
        for (var second = 1; second <= 5; second++)
        {
            Tick(second);
            temperatures.Add(SensorHub.Current.ValueOf(Key)!.Value);
        }

        // ThixSense (or the computer) ended without stopping the log: the record is still open with the zeros of its start
        LogService.Stop();
        SenseStore.Save(LogService.Get(started.Id)! with { End = null, SampleCount = 0, Sensors = started.Sensors, Samples = null });
        AppClock.Pin(Start.AddHours(1));
        LogService.StartWithApp();

        var finished = LogService.Get(started.Id)!;
        Assert.Equal(Start.AddSeconds(5), finished.End);
        Assert.Equal(5, finished.SampleCount);
        Assert.Equal(Math.Round(temperatures.Min(), 3), finished.Sensors[0].Minimum, 3);
        Assert.Equal(Math.Round(temperatures.Max(), 3), finished.Sensors[0].Maximum, 3);
        Assert.Equal(temperatures.Average(), finished.Sensors[0].Average, 2);
        Assert.NotNull(finished.Samples);
    }

    [Fact]
    public void The_times_of_a_log_keep_their_milliseconds_and_the_utc_moment()
    {
        _data.UseDemo(ticks: 1, start: Start);
        LogService.Start(new LogOptions { SensorKeys = [Key], IntervalMs = 250 });
        for (var tick = 1; tick <= 8; tick++)
        {
            AppClock.Pin(Start.AddMilliseconds(250 * tick));
            SensorHub.PollOnceForTests();
        }

        var log = LogService.Stop()!;
        Assert.Equal(Enumerable.Range(1, 8).Select(tick => Start.AddMilliseconds(250 * tick)), LogService.ReadSamples(LogService.Get(log.Id)!).Times);
        var cells = File.ReadAllLines(log.FileName)[1].Split(';');
        Assert.Equal(Start.AddMilliseconds(250).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), cells[0]);
        Assert.Equal("2026-11-30 13:00:00.250", cells[^1]);
    }

    [Fact]
    public void A_log_of_another_time_zone_and_a_log_of_an_older_version_are_read_at_their_moments()
    {
        // written in New York (local time −05:00): the UTC column decides
        var newYork = "Zeit;AMD – CPU [°C];Zeit (UTC)\r\n2026-11-30 08:00:00.500;41,5;2026-11-30 13:00:00.500\r\n";
        var session = new LogSession { ComputerName = "NY-PC", Start = Start, Sensors = OneSensor, Samples = LogService.Pack(newYork) };
        var read = LogService.ReadSamples(session);
        Assert.Equal(new[] { Start.AddMilliseconds(500) }, read.Times);
        Assert.Equal(new[] { 41.5 }, read.Series[0].Values);

        // an older version wrote only the local time without milliseconds: read with this computer's offset at the log's start
        var local = Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var old = LogService.ReadSamples(session with { Samples = LogService.Pack($"Zeit;AMD – CPU [°C]\r\n{local};40\r\n") });
        Assert.Equal(new[] { Start }, old.Times);
        Assert.Equal(new[] { 40d }, old.Series[0].Values);
    }

    [Fact]
    public void A_long_log_is_read_line_by_line_thinned_for_the_chart_and_exported_whole()
    {
        var count = LogService.MaxReadSamples * 2 + 501;
        var samples = Enumerable.Range(0, count).Select(index => (Start.AddSeconds(index), (IReadOnlyList<double?>)new double?[] { index }));
        var file = Path.Combine(_data.Folder, "lang.csv");
        File.WriteAllText(file, LogService.BuildCsv(OneSensor, samples, decimalComma: true), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var session = new LogSession { ComputerName = "ANNA-PC", Start = Start, Sensors = OneSensor, FileName = file };

        // evenly thinned: every n-th sample, from the first on
        var read = LogService.ReadSamples(session);
        Assert.InRange(read.Times.Count, LogService.MaxReadSamples / 2, LogService.MaxReadSamples);
        Assert.Equal(Start, read.Times[0]);
        Assert.Equal(read.Times.Select(time => (time - Start).TotalSeconds), read.Series[0].Values);
        var step = read.Series[0].Values[1];
        Assert.All(read.Series[0].Values.Select((value, index) => (value, index)), pair => Assert.Equal(pair.index * step, pair.value));

        // the export copies the file as it is; never onto itself
        var export = Path.Combine(_data.Folder, "export.csv");
        LogService.Export(session, export);
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(export));
        Assert.Equal("ExportPath", Assert.Throws<BusinessException>(() => LogService.Export(session, file)).Field);
        Assert.Equal(count, File.ReadAllLines(file).Length - 1);

        // samples that came packed are exported with the byte order mark
        var packed = session with { FileName = "", Samples = LogService.Pack(LogService.BuildCsv(OneSensor, samples.Take(3), decimalComma: true)) };
        LogService.Export(packed, export);
        var bytes = File.ReadAllBytes(export);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.StartsWith("Zeit;AMD – CPU [°C];Zeit (UTC)\r\n", Encoding.UTF8.GetString(bytes[3..]), StringComparison.Ordinal);
    }

    [Fact]
    public void Samples_go_to_the_cloud_only_when_the_whole_record_fits()
    {
        var session = new LogSession { Name = "Groß", ComputerName = "ANNA-PC", Start = Start, End = Start.AddHours(2), Sensors = OneSensor };
        Assert.Equal("H4sI", LogService.WithSamples(session, "H4sI").Samples);
        Assert.Null(LogService.WithSamples(session, null).Samples);

        // base64 full of "+" (the JSON writes each one as +) is far too long for one item: the log goes without its samples
        Assert.Null(LogService.WithSamples(session, new string('+', 1_500_000)).Samples);

        // the most Pack lets through fits with any data
        var random = new byte[LogService.MaxSyncedSampleBytes];
        new Random(7).NextBytes(random);
        var largest = session with { Samples = Convert.ToBase64String(random) };
        Assert.True(SenseStore.Serialize(largest).Length <= SyncContract.MaxDataLength);
        Assert.NotNull(LogService.WithSamples(session, largest.Samples).Samples);

        // a CSV that does not pack small enough is not packed at all
        var more = new byte[LogService.MaxSyncedSampleBytes];
        new Random(8).NextBytes(more);
        Assert.Null(LogService.Pack(Convert.ToBase64String(random) + Convert.ToBase64String(more)));
    }

    [Fact]
    public void A_log_checks_name_and_note_at_its_start()
    {
        _data.UseDemo(ticks: 1, start: Start);
        Assert.Equal("Note", Assert.Throws<BusinessException>(() => LogService.Start(new LogOptions { Note = new string('a', LogService.MaxNoteLength + 1) })).Field);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => LogService.Start(new LogOptions { Name = new string('a', LogService.MaxNameLength + 1) })).Field);
        Assert.False(LogService.IsRunning);

        // a note of the longest length can be saved again later
        var log = LogService.Start(new LogOptions { Note = new string('a', LogService.MaxNoteLength), SensorKeys = [Key] });
        LogService.Stop();
        Assert.Equal("Neu", LogService.Update(log.Id, "Neu", LogService.Get(log.Id)!.Note).Name);
    }

    private static void Tick(int second)
    {
        AppClock.Pin(Start.AddSeconds(second));
        SensorHub.PollOnceForTests();
    }

    /// <summary>A log file on a disk that fills up: from <see cref="IsFull"/> on every write and flush fails like a full disk.</summary>
    private sealed class FullDiskStream(string path) : Stream
    {
        private readonly FileStream _file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);

        public bool IsFull { get; set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _file.Length;

        public override long Position
        {
            get => _file.Position;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ThrowWhenFull();
            _file.Write(buffer, offset, count);
        }

        public override void Flush()
        {
            ThrowWhenFull();
            _file.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _file.Dispose();
            }

            base.Dispose(disposing);
        }

        private void ThrowWhenFull()
        {
            if (IsFull)
            {
                throw new IOException("Auf dem Datenträger ist nicht genügend Speicherplatz verfügbar.");
            }
        }
    }
}
