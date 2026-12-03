using System.Diagnostics;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;

namespace ThixSense.Core.Business;

/// <summary>
/// The heart of ThixSense: polls the sensor source on its own background thread (never the UI thread) at the interval of the settings, keeps the
/// statistics of every sensor (current, minimum, maximum, average, count) and a short history of its values (the last
/// <see cref="AppSettings.HistoryMinutes"/>), and raises <see cref="Updated"/> after every tick. A source that throws is logged and tried again at
/// the next tick – the hub never crashes; when <see cref="ISensorSource.Poll"/> says the hardware changed, it discovers again.
/// After every tick the alerts are evaluated (<see cref="AlertService.Evaluate"/>).
/// </summary>
public static class SensorHub
{
    public const int MinIntervalMs = SettingsService.MinPollingIntervalMs;
    public const int MaxIntervalMs = SettingsService.MaxPollingIntervalMs;

    private static readonly object Gate = new();
    private static readonly object ThreadGate = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static readonly Dictionary<string, SensorStats> Stats = [];
    private static readonly Dictionary<string, Queue<(DateTimeOffset Time, double Value)>> Histories = [];
    private static ISensorSource? _source;
    private static SensorCatalog _catalog = SensorCatalog.Empty;
    private static SensorCatalog? _sourceCatalog;
    private static SensorSnapshot _current = SensorSnapshot.Empty;
    private static bool _needsDiscover = true;
    private static long _catalogVersion;
    private static int _failures;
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
        Use(source ?? SensorSources.Create(demo: false));
        ListenToSettings();
        lock (ThreadGate)
        {
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _thread = new Thread(() => Run(token)) { IsBackground = true, Name = "ThixSense sensor hub", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        Log.Info($"Sensor hub started with {_source!.Status.SourceName} ({_source.Status.State}), every {Interval.TotalMilliseconds:0} ms");
    }

    /// <summary>Stops polling and disposes the source (at exit; the snapshot goes back to empty).</summary>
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
        if (thread is not null && thread != Thread.CurrentThread && !thread.Join(TimeSpan.FromSeconds(3)))
        {
            Log.Warning("The sensor hub did not stop within 3 s");
        }

        Use(null);
    }

    /// <summary>Starts minimum, maximum and average anew from the current values (the history stays).</summary>
    public static void ResetStatistics()
    {
        SensorSnapshot snapshot;
        lock (Gate)
        {
            foreach (var key in Stats.Keys.ToList())
            {
                Stats[key] = SensorStats.First(Stats[key].Current);
            }

            snapshot = _current = _current with { Stats = new Dictionary<string, SensorStats>(Stats) };
        }

        Raise(snapshot);
    }

    /// <summary>The values of a sensor over the last <see cref="HistoryWindow"/>, oldest first (empty: unknown sensor).</summary>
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

    private static SensorSnapshot Tick()
    {
        SensorSnapshot snapshot;
        lock (Gate)
        {
            if (_source is not { } source)
            {
                return _current;
            }

            var now = AppClock.UtcNow;
            var status = source.Status;
            try
            {
                var values = ReadValues(source);
                Apply(values, now);
                if (_failures > 0)
                {
                    Log.Info($"The sensor source {status.SourceName} answers again after {_failures} failed ticks");
                }

                _failures = 0;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // logged and tried again at the next tick (with a new discovery): a sensor source never ends ThixSense
                _failures++;
                _needsDiscover = true;
                if (_failures == 1 || _failures % 60 == 0)
                {
                    Log.Warning($"The sensor source {status.SourceName} failed ({_failures}×): {exception.GetType().Name}: {exception.Message}");
                }

                status = new SourceStatus(status.SourceName, SourceState.Unavailable, $"Die Sensorquelle antwortet nicht: {exception.Message}",
                    "ThixSense versucht es bei jeder Abfrage erneut.");
            }

            snapshot = _current = new SensorSnapshot(now, _catalog, new Dictionary<string, SensorStats>(Stats), status);
        }

        Raise(snapshot);
        Evaluate(snapshot);
        return snapshot;
    }

    /// <summary>The values of this tick: discovers first when needed, and again (with one more poll) when the source says the hardware changed.</summary>
    private static Dictionary<string, double> ReadValues(ISensorSource source)
    {
        if (_needsDiscover)
        {
            Discover(source);
        }

        var values = new Dictionary<string, double>();
        if (source.Poll(values))
        {
            return values;
        }

        Discover(source);
        values.Clear();
        source.Poll(values);
        return values;
    }

    private static void Discover(ISensorSource source)
    {
        var found = source.Discover();
        _needsDiscover = false;
        if (ReferenceEquals(found, _sourceCatalog))
        {
            return;
        }

        _sourceCatalog = found;

        // the catalog the snapshots carry: a new version whenever something was discovered anew
        _catalogVersion = Math.Max(_catalogVersion + 1, found.Version);
        _catalog = found with { Version = _catalogVersion };
        var keys = _catalog.Sensors.Select(sensor => sensor.Key).ToHashSet();
        foreach (var gone in Stats.Keys.Where(key => !keys.Contains(key)).ToList())
        {
            Stats.Remove(gone);
            Histories.Remove(gone);
        }
    }

    private static void Apply(Dictionary<string, double> values, DateTimeOffset now)
    {
        var oldest = now - HistoryWindow;
        foreach (var (key, value) in values)
        {
            if (!double.IsFinite(value))
            {
                continue;
            }

            Stats[key] = Stats.TryGetValue(key, out var stats) ? stats.Add(value) : SensorStats.First(value);
            if (!Histories.TryGetValue(key, out var history))
            {
                history = new Queue<(DateTimeOffset Time, double Value)>();
                Histories[key] = history;
            }

            history.Enqueue((now, value));
        }

        foreach (var history in Histories.Values)
        {
            while (history.Count > 0 && history.Peek().Time < oldest)
            {
                history.Dequeue();
            }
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

    /// <summary>Takes a source (or none) and starts everything anew.</summary>
    private static void Use(ISensorSource? source)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_source, source))
            {
                _source?.Dispose();
            }

            _source = source;
            Stats.Clear();
            Histories.Clear();
            _catalog = SensorCatalog.Empty;
            _sourceCatalog = null;
            _needsDiscover = true;
            _failures = 0;
            _current = source is null ? SensorSnapshot.Empty : SensorSnapshot.Empty with { Status = source.Status };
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
}
