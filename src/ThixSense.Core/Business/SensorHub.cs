using System.Diagnostics;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;

namespace ThixSense.Core.Business;

/// <summary>
/// The heart of ThixSense: polls the sensor source on its own background thread (never the UI thread) at the interval of the settings, keeps the
/// statistics of every sensor (current, minimum, maximum, average, count) and a short history of its values (the last
/// <see cref="AppSettings.HistoryMinutes"/>), and raises <see cref="Updated"/> after every tick. A sensor the source leaves out of a tick has no
/// current value in that tick (its minimum, maximum and average stay). A source that throws is logged and tried again – at once, then after 5 s,
/// from the fifth failure in a row every 30 s – the hub never crashes; when <see cref="ISensorSource.Poll"/> says the hardware changed, it
/// discovers again. The source is called outside the hub's lock, so a slow or hanging source never blocks <see cref="History"/>,
/// <see cref="ResetStatistics"/> or <see cref="Stop"/>. After every tick the alerts are evaluated (<see cref="AlertService.Evaluate"/>).
/// </summary>
public static class SensorHub
{
    public const int MinIntervalMs = SettingsService.MinPollingIntervalMs;
    public const int MaxIntervalMs = SettingsService.MaxPollingIntervalMs;

    /// <summary>The most points the history keeps per sensor: a longer window at a short interval is thinned to this.</summary>
    internal const int MaxHistoryPoints = 2400;

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    /// <summary>The hub's state (statistics, history, catalog, snapshot): held only briefly, never around a call into the source.</summary>
    private static readonly object Gate = new();

    /// <summary>One tick at a time (the polling thread, or a tick of a test or the snapshots): held around the calls into the source.</summary>
    private static readonly object TickGate = new();

    private static readonly object ThreadGate = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static readonly Dictionary<string, SensorHistory> Histories = [];

    /// <summary>The statistics of the last tick: a new dictionary whenever they change (the snapshots share it, nobody changes it afterwards).</summary>
    private static Dictionary<string, SensorStats> _stats = [];

    private static ISensorSource? _source;
    private static long _generation;
    private static SensorCatalog _catalog = SensorCatalog.Empty;
    private static SensorCatalog? _sourceCatalog;
    private static SensorSnapshot _current = SensorSnapshot.Empty;
    private static bool _needsDiscover = true;
    private static long _catalogVersion;
    private static int _failures;
    private static DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private static SourceStatus? _failedStatus;
    private static Thread? _thread;
    private static CancellationTokenSource? _stop;
    private static bool _listensToSettings;

    /// <summary>Raised after every tick with the new snapshot – on the polling thread: the UI posts to its own.</summary>
    public static event EventHandler<SensorSnapshot>? Updated;

    /// <summary>The last snapshot (<see cref="SensorSnapshot.Empty"/> before the first tick).</summary>
    public static SensorSnapshot Current => _current;

    /// <summary>The source the hub reads (null: stopped).</summary>
    public static ISensorSource? Source => _source;

    /// <summary>Whether the polling thread runs.</summary>
    public static bool IsRunning => _thread is { IsAlive: true };

    /// <summary>How often the hub polls: the setting, held to 250 ms … 10 s.</summary>
    public static TimeSpan Interval => TimeSpan.FromMilliseconds(Math.Clamp(SettingsService.Get().PollingIntervalMs, MinIntervalMs, MaxIntervalMs));

    /// <summary>How far the history reaches back: the setting (default 10 minutes).</summary>
    public static TimeSpan HistoryWindow => TimeSpan.FromMinutes(Math.Clamp(SettingsService.Get().HistoryMinutes, SettingsService.MinHistoryMinutes, SettingsService.MaxHistoryMinutes));

    /// <summary>
    /// Starts polling <paramref name="source"/> (null: the platform source of this computer, <see cref="SensorSources.Create"/>). A running hub is
    /// stopped first (its source disposed); the statistics and the history start anew.
    /// </summary>
    public static void Start(ISensorSource? source = null)
    {
        Stop();
        var started = source ?? SensorSources.Create(demo: false);
        Use(started);
        ListenToSettings();
        lock (ThreadGate)
        {
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _thread = new Thread(() => Run(token)) { IsBackground = true, Name = "ThixSense sensor hub", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        Log.Info($"Sensor hub started with {started.Status.SourceName} ({started.Status.State}), every {Interval.TotalMilliseconds:0} ms");
    }

    /// <summary>
    /// Stops polling and disposes the source once the polling thread has ended (at exit; the snapshot goes back to empty). A source whose call
    /// does not return within 3 s is left to its thread (never disposed under a running call): the hub stops anyway.
    /// </summary>
    public static void Stop()
    {
        Thread? thread;
        lock (ThreadGate)
        {
            thread = _thread;
            _stop?.Cancel();
            _stop = null;
            _thread = null;
        }

        Wake.Set();
        var hasEnded = thread is null || thread == Thread.CurrentThread || thread.Join(StopTimeout);
        var previous = Use(null);
        if (previous is null)
        {
            return;
        }

        if (!hasEnded)
        {
            Log.Warning($"The sensor hub did not stop within {StopTimeout.TotalSeconds:0} s: a call into {previous.GetType().Name} does not return, the source is left behind");
            return;
        }

        DisposeQuietly(previous);
    }

    /// <summary>Starts minimum, maximum and average anew from the current values (the history stays; a sensor without a value now starts empty).</summary>
    public static void ResetStatistics()
    {
        SensorSnapshot snapshot;
        lock (Gate)
        {
            _stats = _stats.Where(pair => pair.Value.HasCurrent).ToDictionary(pair => pair.Key, pair => SensorStats.First(pair.Value.Current));
            snapshot = _current = _current with { Stats = _stats };
        }

        Raise(snapshot);
    }

    /// <summary>
    /// The values of a sensor over the last <see cref="HistoryWindow"/>, oldest first (empty: unknown sensor). About
    /// <see cref="MaxHistoryPoints"/> points at most: a window that holds more ticks is thinned (the newest point is always the latest value).
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset Time, double Value)> History(string key)
    {
        lock (Gate)
        {
            return Histories.TryGetValue(key, out var history) ? history.ToList() : [];
        }
    }

    /// <summary>Tests and snapshots: the hub reads <paramref name="source"/> without its thread; <see cref="PollOnceForTests"/> runs the ticks.</summary>
    public static void UseSourceForTests(ISensorSource source)
    {
        Stop();
        Use(source);
    }

    /// <summary>One tick now, on this thread (tests and snapshots; the time is <see cref="AppClock.UtcNow"/>): returns its snapshot.</summary>
    internal static SensorSnapshot PollOnceForTests() => Tick();

    // ---- The ticks --------------------------------------------------------------------------------------------------------

    private static void Run(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            Tick();
            var wait = Interval - Stopwatch.GetElapsedTime(started);
            if (wait < TimeSpan.FromMilliseconds(20))
            {
                wait = TimeSpan.FromMilliseconds(20);
            }

            WaitHandle.WaitAny([stop.WaitHandle, Wake], wait);
        }
    }

    /// <summary>
    /// One tick: what the hub needs from its state is taken under <see cref="Gate"/>, the source is called without it, and the result goes into the
    /// state under <see cref="Gate"/> again – unless the source was replaced meanwhile (Stop, Start), then the result is dropped.
    /// </summary>
    private static SensorSnapshot Tick()
    {
        lock (TickGate)
        {
            var now = AppClock.UtcNow;
            ISensorSource source;
            long generation;
            bool needsDiscover;
            bool isWaiting;
            lock (Gate)
            {
                if (_source is null)
                {
                    return _current;
                }

                source = _source;
                generation = _generation;
                needsDiscover = _needsDiscover;
                isWaiting = _failures > 0 && now < _retryAt;
            }

            var reading = isWaiting ? null : Read(source, needsDiscover);
            SensorSnapshot snapshot;
            lock (Gate)
            {
                if (generation != _generation)
                {
                    return _current;
                }

                snapshot = _current = Record(reading, now);
            }

            Raise(snapshot);
            Evaluate(snapshot);
            return snapshot;
        }
    }

    /// <summary>
    /// Calls the source (outside the hub's lock; only this tick touches it): discovers first when needed, and again (with one more poll) when the
    /// source says the hardware changed. The status is read after the calls, so it is the one of this tick.
    /// </summary>
    private static Reading Read(ISensorSource source, bool needsDiscover)
    {
        var values = new Dictionary<string, double>();
        try
        {
            var catalog = needsDiscover ? source.Discover() : null;
            if (!source.Poll(values))
            {
                catalog = source.Discover();
                values.Clear();
                source.Poll(values);
            }

            return new Reading(catalog, values, source.Status, null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new Reading(null, values, StatusOf(source), exception);
        }
    }

    /// <summary>Puts what a tick read into the state (under <see cref="Gate"/>) and returns the tick's snapshot. No reading: the tick waited (back-off).</summary>
    private static SensorSnapshot Record(Reading? reading, DateTimeOffset now)
    {
        if (reading is null || reading.Error is not null)
        {
            if (reading?.Error is { } error)
            {
                Failed(error, reading.Status, now);
            }

            Apply([], now);
            return new SensorSnapshot(now, _catalog, _stats, _failedStatus ?? reading?.Status ?? _current.Status);
        }

        if (reading.Catalog is { } catalog)
        {
            UseCatalog(catalog);
        }

        if (_failures > 0)
        {
            Log.Info($"The sensor source {reading.Status.SourceName} answers again after {_failures} failed ticks");
        }

        _failures = 0;
        _failedStatus = null;
        Apply(reading.Values, now);
        return new SensorSnapshot(now, _catalog, _stats, reading.Status);
    }

    /// <summary>A failed tick: logged, discovered again at the next try – at once after the first failure, then after 5 s, from the fifth on every 30 s.</summary>
    private static void Failed(Exception exception, SourceStatus status, DateTimeOffset now)
    {
        _failures++;
        _needsDiscover = true;
        _retryAt = now + RetryDelay(_failures);
        if (_failures is 1 or 5 || _failures % 20 == 0)
        {
            Log.Warning($"The sensor source {status.SourceName} failed ({_failures}×): {exception.GetType().Name}: {exception.Message}");
        }

        _failedStatus = new SourceStatus(status.SourceName, SourceState.Unavailable,
            F("Die Sensorquelle antwortet nicht: {0}", "The sensor source does not answer: {0}", exception.Message),
            T("ThixSense versucht es in Kürze erneut.", "ThixSense tries again shortly."));
    }

    /// <summary>How long the hub waits after <paramref name="failures"/> failed ticks in a row before it calls the source again.</summary>
    internal static TimeSpan RetryDelay(int failures) => failures switch
    {
        <= 1 => TimeSpan.Zero,
        < 5 => TimeSpan.FromSeconds(5),
        _ => TimeSpan.FromSeconds(30),
    };

    /// <summary>A catalog the source discovered: a new version for the snapshots when it differs; the sensors gone lose their stats and history.</summary>
    private static void UseCatalog(SensorCatalog found)
    {
        _needsDiscover = false;
        if (ReferenceEquals(found, _sourceCatalog))
        {
            return;
        }

        _sourceCatalog = found;
        _catalogVersion = Math.Max(_catalogVersion + 1, found.Version);
        _catalog = found with { Version = _catalogVersion };
        var keys = _catalog.Sensors.Select(sensor => sensor.Key).ToHashSet();
        _stats = _stats.Where(pair => keys.Contains(pair.Key)).ToDictionary();
        foreach (var gone in Histories.Keys.Where(key => !keys.Contains(key)).ToList())
        {
            Histories.Remove(gone);
        }
    }

    /// <summary>The values of a tick: every sensor without a value in it loses its current value (minimum, maximum and average stay).</summary>
    private static void Apply(Dictionary<string, double> values, DateTimeOffset now)
    {
        var stats = new Dictionary<string, SensorStats>(Math.Max(_stats.Count, values.Count));
        foreach (var (key, previous) in _stats)
        {
            stats[key] = previous.WithoutCurrent();
        }

        var window = HistoryWindow;
        var spacing = window / MaxHistoryPoints;
        foreach (var (key, value) in values)
        {
            if (!double.IsFinite(value))
            {
                continue;
            }

            stats[key] = stats.TryGetValue(key, out var previous) ? previous.Add(value) : SensorStats.First(value);
            if (!Histories.TryGetValue(key, out var history))
            {
                history = new SensorHistory();
                Histories[key] = history;
            }

            history.Add(now, value, spacing);
        }

        _stats = stats;
        var oldest = now - window;
        foreach (var history in Histories.Values)
        {
            history.DropBefore(oldest);
        }
    }

    private static void Raise(SensorSnapshot snapshot)
    {
        try
        {
            Updated?.Invoke(null, snapshot);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error("A listener of the sensor hub failed", exception);
        }
    }

    private static void Evaluate(SensorSnapshot snapshot)
    {
        try
        {
            AlertService.Evaluate(snapshot);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error("Evaluating the alerts failed", exception);
        }
    }

    /// <summary>Takes a source (or none) and starts everything anew; returns the source it read before (the caller disposes it).</summary>
    private static ISensorSource? Use(ISensorSource? source)
    {
        lock (Gate)
        {
            var previous = _source;
            _source = source;
            _generation++;
            _stats = [];
            Histories.Clear();
            _catalog = SensorCatalog.Empty;
            _sourceCatalog = null;
            _needsDiscover = true;
            _failures = 0;
            _failedStatus = null;
            _retryAt = DateTimeOffset.MinValue;
            _current = source is null ? SensorSnapshot.Empty : SensorSnapshot.Empty with { Status = StatusOf(source) };
            return ReferenceEquals(previous, source) ? null : previous;
        }
    }

    /// <summary>The status of a source; one that throws even there is unavailable.</summary>
    private static SourceStatus StatusOf(ISensorSource source)
    {
        try
        {
            return source.Status;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new SourceStatus(source.GetType().Name, SourceState.Unavailable,
                F("Die Sensorquelle antwortet nicht: {0}", "The sensor source does not answer: {0}", exception.Message));
        }
    }

    private static void DisposeQuietly(ISensorSource source)
    {
        try
        {
            source.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"The sensor source {source.GetType().Name} did not close cleanly: {exception.Message}");
        }
    }

    /// <summary>A new interval applies at once (the thread waits no longer than needed).</summary>
    private static void ListenToSettings()
    {
        if (_listensToSettings)
        {
            return;
        }

        _listensToSettings = true;
        SettingsService.Changed += (_, _) => Wake.Set();
    }

    /// <summary>What one tick read from the source: a catalog when it discovered, the values, the status after the calls, or the error.</summary>
    private sealed record Reading(SensorCatalog? Catalog, Dictionary<string, double> Values, SourceStatus Status, Exception? Error);

    /// <summary>
    /// The recent values of one sensor, oldest first: a ring of times and values that grows and shrinks with what it holds. When the window holds
    /// more ticks than <see cref="MaxHistoryPoints"/> (a short interval and a long window), a new value replaces the newest point while that one is
    /// closer than the spacing to the point before it – so the newest point is always the latest value.
    /// </summary>
    private sealed class SensorHistory
    {
        private const int InitialCapacity = 16;

        private long[] _ticks = new long[InitialCapacity];
        private double[] _values = new double[InitialCapacity];
        private int _head;
        private int _count;

        public void Add(DateTimeOffset time, double value, TimeSpan spacing)
        {
            var ticks = time.UtcTicks;

            // the newest point is still too close to the one before: the new value takes its place (the points before it keep the spacing)
            if (_count >= 2 && TicksAt(_count - 1) - TicksAt(_count - 2) < spacing.Ticks)
            {
                Set(_count - 1, ticks, value);
                return;
            }

            if (_count == _ticks.Length)
            {
                Resize(_ticks.Length * 2);
            }

            Set(_count, ticks, value);
            _count++;
        }

        public void DropBefore(DateTimeOffset oldest)
        {
            var limit = oldest.UtcTicks;
            while (_count > 0 && _ticks[_head] < limit)
            {
                _head = (_head + 1) % _ticks.Length;
                _count--;
            }

            // a shorter window (setting) frees what it no longer needs
            if (_ticks.Length > InitialCapacity && _count < _ticks.Length / 4)
            {
                Resize(Math.Max(InitialCapacity, _ticks.Length / 2));
            }
        }

        public List<(DateTimeOffset Time, double Value)> ToList()
        {
            var list = new List<(DateTimeOffset Time, double Value)>(_count);
            for (var index = 0; index < _count; index++)
            {
                var at = (_head + index) % _ticks.Length;
                list.Add((new DateTimeOffset(_ticks[at], TimeSpan.Zero), _values[at]));
            }

            return list;
        }

        private long TicksAt(int index) => _ticks[(_head + index) % _ticks.Length];

        private void Set(int index, long ticks, double value)
        {
            var at = (_head + index) % _ticks.Length;
            _ticks[at] = ticks;
            _values[at] = value;
        }

        private void Resize(int capacity)
        {
            var ticks = new long[capacity];
            var values = new double[capacity];
            for (var index = 0; index < _count; index++)
            {
                var at = (_head + index) % _ticks.Length;
                ticks[index] = _ticks[at];
                values[index] = _values[at];
            }

            _ticks = ticks;
            _values = values;
            _head = 0;
        }
    }
}
