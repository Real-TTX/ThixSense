using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>An alert that fired: the rule, the sensor of this computer it watched, the value (base unit) and when.</summary>
public sealed record AlertEvent(AlertRule Rule, SensorInfo Sensor, double Value, DateTimeOffset Time);

/// <summary>
/// The alerts (<see cref="AlertRule"/>, synced in "alerts"): create, change, delete with validation, and the evaluation after every tick of the hub
/// (<see cref="Evaluate"/>): a rule fires when its sensor – by key, or by role on any computer – stays above or below the threshold for
/// <see cref="AlertRule.DurationSeconds"/>; then <see cref="Fired"/> (the app notifies) and, when the rule says so, a log starts. It rearms after
/// the value was back for <see cref="AlertRule.DurationSeconds"/>, and fires again not before <see cref="AlertRule.CooldownMinutes"/>.
/// </summary>
public static class AlertService
{
    public const int MaxNameLength = 100;
    public const int MaxDurationSeconds = 3600;
    public const int MaxCooldownMinutes = 1440;

    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, RuleState> States = [];
    private static List<AlertRule>? _rules;

    static AlertService()
    {
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Alert)
            {
                lock (Gate)
                {
                    _rules = null;
                }
            }
        };
    }

    /// <summary>Raised when a rule fires (on the polling thread of the hub: the UI posts).</summary>
    public static event EventHandler<AlertEvent>? Fired;

    /// <summary>Every rule, by name.</summary>
    public static IReadOnlyList<AlertRule> List() =>
        SenseStore.Load<AlertRule>().OrderBy(rule => rule.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static AlertRule? Get(Guid id) => SenseStore.Find<AlertRule>(id);

    /// <summary>The rules that are fired right now (their value is still beyond the threshold).</summary>
    public static IReadOnlyCollection<Guid> ActiveRules()
    {
        lock (Gate)
        {
            return States.Where(state => state.Value.IsFired).Select(state => state.Key).ToList();
        }
    }

    public static AlertRule Create(AlertInput input)
    {
        Validate(input);
        var now = AppClock.Stamp();
        var rule = Apply(new AlertRule { CreateDate = now, UpdateDate = now }, input);
        Save(rule);
        return rule;
    }

    public static AlertRule Update(Guid id, AlertInput input)
    {
        var existing = Get(id) ?? throw new BusinessException(T("Diese Warnung gibt es nicht mehr.", "This alert no longer exists."));
        Validate(input);
        var rule = Apply(existing with { UpdateDate = AppClock.Stamp() }, input);
        Save(rule);
        lock (Gate)
        {
            States.Remove(id);
        }

        return rule;
    }

    public static void Delete(Guid id)
    {
        if (Get(id) is null)
        {
            throw new BusinessException(T("Diese Warnung gibt es nicht mehr.", "This alert no longer exists."));
        }

        SenseStore.Delete(EntityKind.Alert, id, AppClock.Stamp(), keepTombstone: true);
        lock (Gate)
        {
            States.Remove(id);
            _rules = null;
        }

        DataEvents.Raise(EntityKind.Alert, id);
        SyncService.Kick();
    }

    /// <summary>What the form shows of a rule.</summary>
    public static AlertInput ToInput(AlertRule rule) => new()
    {
        Name = rule.Name, SensorKey = rule.SensorKey, Role = rule.Role, SensorName = rule.SensorName, Kind = rule.Kind, ComputerId = rule.ComputerId,
        Comparison = rule.Comparison, Threshold = rule.Threshold, DurationSeconds = rule.DurationSeconds, CooldownMinutes = rule.CooldownMinutes,
        Notify = rule.Notify, StartLog = rule.StartLog, IsEnabled = rule.IsEnabled,
    };

    /// <summary>Whether the rule is meant for this computer (no computer named, or this one).</summary>
    public static bool AppliesHere(AlertRule rule) => rule.ComputerId is null || rule.ComputerId == ComputerService.ThisComputerId;

    /// <summary>The sensor of this computer the rule watches: by key, else by role (null: this computer has none).</summary>
    public static SensorInfo? SensorOf(AlertRule rule, SensorCatalog catalog) =>
        (rule.SensorKey.Length > 0 ? catalog.Find(rule.SensorKey) : null) ?? (rule.SensorKey.Length == 0 ? catalog.FindRole(rule.Role) : null);

    /// <summary>The rules of this computer that watch <paramref name="sensor"/> (by its key, or by its role), by name: the sensor's tab "Warnungen".</summary>
    public static IReadOnlyList<AlertRule> RulesFor(SensorInfo sensor, SensorCatalog catalog) =>
        List().Where(rule => AppliesHere(rule) && SensorOf(rule, catalog)?.Key == sensor.Key).ToList();

    /// <summary>"CPU-Temperatur über 90 °C für 10 s" – the rule in words (the list, the notification).</summary>
    public static string Describe(AlertRule rule)
    {
        var sensor = rule.SensorName.Length > 0 ? rule.SensorName : SensorFormat.RoleName(rule.Role);
        var comparison = rule.Comparison == AlertComparison.Above ? T("über", "above") : T("unter", "below");
        var duration = rule.DurationSeconds > 0 ? F(" für {0}", " for {0}", SensorFormat.Duration(rule.DurationSeconds)) : "";
        return $"{sensor} {comparison} {SensorFormat.Value(rule.Kind, rule.Threshold)}{duration}";
    }

    /// <summary>
    /// Checks every enabled rule of this computer against the snapshot (the hub calls it after every tick). Fires <see cref="Fired"/> and starts a
    /// log where the rule says so. A rule whose sensor is gone or gives no value in this tick starts over (only its cooldown stays).
    /// </summary>
    public static void Evaluate(SensorSnapshot snapshot)
    {
        var fired = new List<AlertEvent>();
        lock (Gate)
        {
            _rules ??= SenseStore.Load<AlertRule>();
            foreach (var rule in _rules.Where(rule => rule.IsEnabled && AppliesHere(rule)))
            {
                if (SensorOf(rule, snapshot.Catalog) is not { } sensor || snapshot.ValueOf(sensor.Key) is not { } value)
                {
                    if (States.TryGetValue(rule.Id, out var orphaned))
                    {
                        orphaned.StartOver();
                    }

                    continue;
                }

                if (!States.TryGetValue(rule.Id, out var state))
                {
                    state = new RuleState();
                    States[rule.Id] = state;
                }

                if (Step(rule, state, value, snapshot.Time))
                {
                    fired.Add(new AlertEvent(rule, sensor, value, snapshot.Time));
                }
            }
        }

        foreach (var alert in fired)
        {
            Announce(alert);
        }
    }

    /// <summary>Tests start without rules and states (another data folder).</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _rules = null;
            States.Clear();
        }
    }

    /// <summary>One rule, one value: true when it fires now.</summary>
    private static bool Step(AlertRule rule, RuleState state, double value, DateTimeOffset now)
    {
        var beyond = rule.Comparison == AlertComparison.Above ? value > rule.Threshold : value < rule.Threshold;
        var duration = TimeSpan.FromSeconds(rule.DurationSeconds);
        if (beyond)
        {
            state.BackSince = null;
            state.BeyondSince ??= now;
            var cooledDown = state.LastFired is not { } last || now - last >= TimeSpan.FromMinutes(rule.CooldownMinutes);
            if (state.IsFired || !cooledDown || now - state.BeyondSince.Value < duration)
            {
                return false;
            }

            state.IsFired = true;
            state.LastFired = now;
            return true;
        }

        state.BeyondSince = null;
        if (!state.IsFired)
        {
            return false;
        }

        state.BackSince ??= now;
        if (now - state.BackSince.Value >= duration)
        {
            state.IsFired = false;
            state.BackSince = null;
        }

        return false;
    }

    /// <summary>A rule fired: first the notification (nothing may keep it back), then the log the rule asks for.</summary>
    private static void Announce(AlertEvent alert)
    {
        Log.Info($"Alert fired: {alert.Rule.Name} ({alert.Sensor.Key} = {alert.Value:0.###})");
        try
        {
            Fired?.Invoke(null, alert);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error($"A listener of alert {alert.Rule.Name} failed", exception);
        }

        if (alert.Rule.StartLog && !LogService.IsRunning)
        {
            StartLogFor(alert);
        }
    }

    private static void StartLogFor(AlertEvent alert)
    {
        try
        {
            LogService.Start(new LogOptions { Name = F("Warnung: {0}", "Alert: {0}", alert.Rule.Name), Note = Describe(alert.Rule) });
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // a log that cannot start (folder gone, disk full …) never keeps back the other alerts of this tick
            Log.Warning($"The log of alert {alert.Rule.Name} could not start: {exception.Message}");
        }
    }

    private static void Validate(AlertInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), nameof(AlertInput.Name));
        }

        if (input.Name.Trim().Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(AlertInput.Name));
        }

        var byRole = IsByRole(input);
        if (byRole && input.Role == SensorRole.None)
        {
            throw new BusinessException(T("Bitte einen Sensor wählen.", "Please choose a sensor."), nameof(AlertInput.SensorKey));
        }

        if (!Enum.IsDefined(input.Comparison) || !Enum.IsDefined(input.Kind) || !Enum.IsDefined(input.Role))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."));
        }

        var kind = byRole ? SensorFormat.KindOf(input.Role) : input.Kind;
        if (!double.IsFinite(input.Threshold) || !IsPlausible(kind, input.Threshold))
        {
            throw new BusinessException(T("Dieser Schwellwert ist für diesen Sensor nicht möglich.", "This threshold is not possible for this sensor."), nameof(AlertInput.Threshold));
        }

        if (input.DurationSeconds is < 0 or > MaxDurationSeconds)
        {
            throw new BusinessException(F("Die Dauer muss zwischen 0 und {0} Sekunden liegen.", "The duration must be between 0 and {0} seconds.", MaxDurationSeconds), nameof(AlertInput.DurationSeconds));
        }

        if (input.CooldownMinutes is < 0 or > MaxCooldownMinutes)
        {
            throw new BusinessException(F("Die Pause muss zwischen 0 und {0} Minuten liegen.", "The cooldown must be between 0 and {0} minutes.", MaxCooldownMinutes), nameof(AlertInput.CooldownMinutes));
        }
    }

    /// <summary>A threshold a sensor of the kind can reach (in the base unit).</summary>
    private static bool IsPlausible(SensorKind kind, double threshold) => kind switch
    {
        SensorKind.Temperature => threshold is >= -60 and <= 250,
        SensorKind.Load or SensorKind.Control or SensorKind.Level or SensorKind.Humidity => threshold is >= 0 and <= 100,
        SensorKind.Voltage => threshold is >= -30 and <= 1000,
        _ => threshold >= 0,
    };

    /// <summary>A rule by role (no sensor key): it watches the sensor of that role on every computer it applies to.</summary>
    private static bool IsByRole(AlertInput input) => string.IsNullOrWhiteSpace(input.SensorKey);

    /// <summary>
    /// The rule with the form's values. A sensor key means a sensor of one computer (keys are the same on every computer with the same chip, but
    /// need not mean the same there): a rule by key without a computer is for this one.
    /// </summary>
    private static AlertRule Apply(AlertRule rule, AlertInput input) => rule with
    {
        Name = input.Name.Trim(),
        SensorKey = input.SensorKey.Trim(),
        Role = input.Role,
        SensorName = input.SensorName.Trim(),
        Kind = IsByRole(input) ? SensorFormat.KindOf(input.Role) : input.Kind,
        ComputerId = IsByRole(input) ? input.ComputerId : input.ComputerId ?? ComputerService.ThisComputerId,
        Comparison = input.Comparison,
        Threshold = input.Threshold,
        DurationSeconds = input.DurationSeconds,
        CooldownMinutes = input.CooldownMinutes,
        Notify = input.Notify,
        StartLog = input.StartLog,
        IsEnabled = input.IsEnabled,
    };

    private static void Save(AlertRule rule)
    {
        SenseStore.Save(rule);
        lock (Gate)
        {
            _rules = null;
        }

        DataEvents.Raise(EntityKind.Alert, rule.Id);
        SyncService.Kick();
    }

    /// <summary>Where a rule stands: since when its value is beyond (or back), whether it fired and when last.</summary>
    private sealed class RuleState
    {
        public DateTimeOffset? BeyondSince { get; set; }

        public DateTimeOffset? BackSince { get; set; }

        public bool IsFired { get; set; }

        public DateTimeOffset? LastFired { get; set; }

        /// <summary>Its sensor is gone or gives no value now: not fired, nothing counting – only the cooldown stays.</summary>
        public void StartOver()
        {
            BeyondSince = null;
            BackSince = null;
            IsFired = false;
        }
    }
}
