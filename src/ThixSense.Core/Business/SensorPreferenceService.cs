using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// How the sensors of this computer are shown, per sensor key: an own name, hidden, a favourite (the compact view and the overview, in their
/// order), "im Infobereich" (at most <see cref="MaxTraySensors"/>); and what the compact view shows. Kept in the synced
/// <see cref="SensorPreferences"/> of this computer (key = <see cref="ComputerService.ThisComputerId"/>), so they come back after a new installation.
/// </summary>
public static class SensorPreferenceService
{
    public const int MaxTraySensors = 4;
    public const int MaxCustomNameLength = 80;

    private static readonly object Gate = new();
    private static SensorPreferences? _cached;

    static SensorPreferenceService()
    {
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Preferences)
            {
                lock (Gate)
                {
                    _cached = null;
                }
            }
        };
    }

    /// <summary>The preferences of this computer (empty ones when there are none yet).</summary>
    public static SensorPreferences Get()
    {
        lock (Gate)
        {
            return _cached ??= SenseStore.Find<SensorPreferences>(ComputerService.ThisComputerId) ?? new SensorPreferences { Id = ComputerService.ThisComputerId };
        }
    }

    /// <summary>The preference of one sensor (the defaults when it has none).</summary>
    public static SensorPreference Of(string sensorKey) => Get().Sensors.TryGetValue(sensorKey, out var preference) ? preference : new SensorPreference();

    /// <summary>The name a sensor is shown with: its own name, else the name of the source.</summary>
    public static string DisplayName(SensorInfo sensor) => Of(sensor.Key).CustomName is { Length: > 0 } name ? name : sensor.Name;

    /// <summary>The favourites of the catalog in their order (sensors this computer does not have now are left out).</summary>
    public static IReadOnlyList<SensorInfo> Favorites(SensorCatalog catalog)
    {
        var preferences = Get().Sensors;
        return catalog.Sensors
            .Where(sensor => preferences.TryGetValue(sensor.Key, out var preference) && preference.IsFavorite)
            .OrderBy(sensor => preferences[sensor.Key].FavoriteOrder)
            .ToList();
    }

    /// <summary>The sensors shown in the tray / menu bar (at most four), in the order of the favourites, then of the catalog.</summary>
    public static IReadOnlyList<SensorInfo> TraySensors(SensorCatalog catalog)
    {
        var preferences = Get().Sensors;
        return catalog.Sensors
            .Where(sensor => preferences.TryGetValue(sensor.Key, out var preference) && preference.ShowInTray)
            .OrderBy(sensor => preferences[sensor.Key].IsFavorite ? preferences[sensor.Key].FavoriteOrder : int.MaxValue)
            .Take(MaxTraySensors)
            .ToList();
    }

    /// <summary>
    /// Sets the preference of a sensor (checked: the name's length, at most four in the tray – counted among the sensors this computer has now, so
    /// the preferences of hardware that is gone never block the tray). A favourite new to the list goes last.
    /// </summary>
    public static SensorPreference Set(string sensorKey, SensorPreference preference)
    {
        if (string.IsNullOrWhiteSpace(sensorKey))
        {
            throw new BusinessException(T("Dieser Sensor ist unbekannt.", "This sensor is unknown."));
        }

        preference = preference with { CustomName = preference.CustomName.Trim() };
        if (preference.CustomName.Length > MaxCustomNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxCustomNameLength),
                nameof(SensorPreference.CustomName));
        }

        var current = Get();
        var others = current.Sensors.Where(pair => pair.Key != sensorKey).ToList();
        var present = PresentKeys();
        if (preference.ShowInTray && others.Count(pair => pair.Value.ShowInTray && IsPresent(pair.Key, present)) >= MaxTraySensors)
        {
            throw new BusinessException(F("Höchstens {0} Sensoren können im Infobereich stehen.", "At most {0} sensors can be in the notification area.", MaxTraySensors),
                nameof(SensorPreference.ShowInTray));
        }

        var before = Of(sensorKey);
        if (preference.IsFavorite && !before.IsFavorite)
        {
            var last = others.Where(pair => pair.Value.IsFavorite).Select(pair => pair.Value.FavoriteOrder).DefaultIfEmpty(-1).Max();
            preference = preference with { FavoriteOrder = last + 1 };
        }

        var sensors = others.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (!preference.IsDefault)
        {
            sensors[sensorKey] = preference;
        }

        Save(current with { Sensors = sensors });
        return preference;
    }

    /// <summary>Marks a sensor as favourite (last in the order) or takes it out.</summary>
    public static void SetFavorite(string sensorKey, bool isFavorite) => Set(sensorKey, Of(sensorKey) with { IsFavorite = isFavorite });

    /// <summary>
    /// Moves a favourite to another place among the favourites this computer has now (0 = first, as <see cref="Favorites"/> lists them); the others
    /// close up, favourites of hardware that is gone keep their place among them.
    /// </summary>
    public static void MoveFavorite(string sensorKey, int newIndex)
    {
        var current = Get();
        var favorites = current.Sensors.Where(pair => pair.Value.IsFavorite).OrderBy(pair => pair.Value.FavoriteOrder).Select(pair => pair.Key).ToList();
        if (!favorites.Remove(sensorKey))
        {
            throw new BusinessException(T("Dieser Sensor ist kein Favorit.", "This sensor is not a favorite."));
        }

        var present = PresentKeys();
        var shown = favorites.Where(key => IsPresent(key, present)).ToList();
        var position = newIndex <= 0 || shown.Count == 0 ? 0
            : newIndex >= shown.Count ? favorites.IndexOf(shown[^1]) + 1
            : favorites.IndexOf(shown[newIndex]);
        favorites.Insert(position, sensorKey);
        var sensors = current.Sensors.ToDictionary(pair => pair.Key, pair => pair.Value);
        for (var order = 0; order < favorites.Count; order++)
        {
            sensors[favorites[order]] = sensors[favorites[order]] with { FavoriteOrder = order };
        }

        Save(current with { Sensors = sensors });
    }

    /// <summary>What the compact view shows (1 – 3 columns).</summary>
    public static void SetCompact(CompactOptions options)
    {
        if (options.Columns is < 1 or > 3)
        {
            throw new BusinessException(T("Die Kompaktansicht hat 1 bis 3 Spalten.", "The compact view has 1 to 3 columns."), nameof(CompactOptions.Columns));
        }

        Save(Get() with { Compact = options });
    }

    /// <summary>Tests start without the preferences of another data folder.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _cached = null;
        }
    }

    /// <summary>The sensor keys of the hub's current catalog (null: no catalog yet – then every stored key counts).</summary>
    private static HashSet<string>? PresentKeys()
    {
        var sensors = SensorHub.Current.Catalog.Sensors;
        return sensors.Count == 0 ? null : sensors.Select(sensor => sensor.Key).ToHashSet();
    }

    private static bool IsPresent(string key, HashSet<string>? present) => present is null || present.Contains(key);

    private static void Save(SensorPreferences preferences)
    {
        var now = AppClock.Stamp();
        var saved = preferences with
        {
            Id = ComputerService.ThisComputerId,
            CreateDate = preferences.CreateDate == default ? now : preferences.CreateDate,
            UpdateDate = now,
        };
        SenseStore.Save(saved);
        lock (Gate)
        {
            _cached = saved;
        }

        DataEvents.Raise(EntityKind.Preferences, saved.Id);
        SyncService.Kick();
    }
}
