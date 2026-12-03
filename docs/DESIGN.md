# ThixSense – Design

ThixSense is a **hardware monitor for Windows and macOS** – an alternative to HWiNFO: every sensor of the computer (temperatures, clocks, loads,
power, voltages, currents, fans, drives, network, battery) with **Aktuell / Minimum / Maximum / Durchschnitt**, a **system summary**
(HWiNFO's "Summary"), a **compact view** (a small window always in front), **values in the tray / menu bar**, **logging** (CSV, sessions,
charts), **alerts** (rules that notify) and **devices** (every computer of the account through ThixCloud). UI language German; code,
comments and identifiers English. Desktop app with window + tray / menu bar icon, autostart, setup, OTA updates (optional full auto update).

The scaffolding (setup, updates, autostart, tray, sync, settings, self test, snapshots, CI, MatDesktop, the controls) is ThixFlash's; the
domain is new. App id in MatCloud: **`sense`** (contract 1.18.0). Accent **`#E11D48`** (white text on it 4.7 : 1; Oklab distance ≥ 0.50
to every app of the family, IDENT-04).

## Rules (from the owner's guidelines – they are not negotiable)

- Avalonia 11.3, .NET 10, Microsoft C# conventions, human-readable names, little nesting (early returns).
- **Business layer = static classes.** No database / file / registry / HTTP / sensor access in models or UI. **Permission checks always (also)
  in the business layer** (`AccessPolicy` = policies an administrator sets; `ElevationService` = what needs administrator rights).
- UI: list page + one create/update page (with delete) for CRUD entities; **toolbar above lists** (search, filter, sort); actions **below,
  left-aligned, positive → negative, delete with a gap**; pagination below the table; buttons in one row; icons where they make sense;
  **one code base per control** (DataTable, ListToolbar, PageLayout, ActionBar, Tabs …), several instances per page must work; hide what
  does not apply; tabs for areas of one item; distance between tiles; **About through the version bottom left**; **no command palette**.
- Versioning: release `<major>.<minor>.<build>-<date>` (main), nightly `nightly-<build>-<date>` (dev), local `local-<date>`.
- Commits: author Matthias Schmoldt only, no co-author trailers, no other names in commits or branch names.
- Chrome colours only from MatDesktop's theme (`Mat.*` resources); ThixSense gives only its accent. Data colours (charts) from `DataColors`.

## Map

```
src/ThixSense.Core
  MatCloud/        COPY of MatCloud's contract (never edited here)
  Models/          Sensors.cs (HardwareKind, SensorKind, SensorRole, HardwareInfo, SensorInfo, SensorCatalog, SensorStats, SensorValue,
                   SensorSnapshot, SourceState, SourceStatus, SensorUnits), SystemSummary.cs, Entities.cs (SenseEntity, AlertRule, LogSession,
                   ComputerEntry, SensorPreferences), AppSettings.cs, DataPalette.cs, InstallerConfig.cs, BusinessException.cs
  Sensors/         ISensorSource, NullSensorSource, DemoSensorSource (simulation for snapshots/tests/--demo), SensorSources (picks the source of
                   this platform), Windows/ (LibreHardwareMonitor in process plus ThixSense's own readers for CPU power and clocks and the
                   drives, the sensor service: its host, pipe server and pipe client, PawnIO, the mapping to ThixSense's kinds, names and
                   roles, the sensors report), Mac/ (IOKit SMC, IOHID temperatures, IOReport power and clocks, Mach load/memory, sysctl,
                   network, battery, disks, GPU)
  SystemInfo/      WindowsSystemInfo (+ Windows/: registry, GetLogicalProcessorInformationEx, SMBIOS through LHM, SetupAPI, IOCTLs,
                   QueryDisplayConfig, GetIfTable2 – no WMI), MacSystemInfo (+ Mac/: sysctl + IORegistry + system_profiler -json)
  Business/        SensorHub (polling, stats, history, events), SensorFormat (units, °C/°F, German numbers), SensorPreferenceService,
                   LogService (sessions, CSV writer/reader, statistics), AlertService (rules CRUD + evaluation), ComputerService (this computer's
                   status for the cloud, the other computers), SystemInfoService, SensorServiceManager (Windows: install/update/remove the
                   service, PawnIO state – through ElevationService), ElevationService, ReportService, SenseSyncItems, SyncService,
                   SettingsService, AccessPolicy, AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle, SampleData,
                   DataEvents
  Infrastructure/  SenseStore (SQLite sense.db), SettingsStore, TokenStore, CloudClient, AppPaths, AppInfo, AppClock, Log, ProblemReports,
                   ProcessRunner
  Platform/        FileSystemActions, WindowActivation, Windows/ShellLink, Mac/ObjC, Mac/MacTrash
src/ThixSense
  App / Program    start-up; "--sensor-service [--console]" (Windows service host), "--elevated <job.json> <sha256>" (install/update/remove
                   the service and PawnIO, the uninstall), "--sensors-report <file>", "--demo"
  MainWindow       MatTitleBar (middle: a running log with its time – else the state of the sensor source –, the button "Kompaktansicht");
                   MatNav: Übersicht, Sensoren, System, Protokolle, Warnungen, Geräte, Einstellungen; foot: cloud state, version = About
  Pages/           OverviewPage, SensorsPage (+ SensorDetailView), SystemPage, LogsPage (+ LogForm, LogStartForm), AlertsPage (+ AlertForm),
                   DevicesPage (+ DeviceDetail), SettingsPage, AboutPage
  Compact/         CompactWindow (small, borderless, always on top, the favourite sensors with value and a sparkline)
  Controls/        DataTable (+ Pager, grouped rows), ListToolbar, PageLayout, ActionBar, IconLabel, InfoBar, FormErrors, StatTile,
                   TilePanel, SummaryView (the summary tabs), LineChart, Sparkline, ChartPaint (what both charts share), ChartScale, DataColors,
                   HubFollower, SensorTree (the grouped sensor table)
  Tray/            TrayIcon (menu with the favourite values; optional value icons in the tray), TrayValueIcon (renders a number into an icon)
tests/ThixSense.Tests  CoreTests, SensorTests, LogTests, SyncTests (FakeCloud), PlatformTests, WindowsTests, MacTests, UiTests and the UI tests
                       of each area (SensorUiTests, LogAlertUiTests, SettingsDevicesUiTests, CompactTrayUiTests, NarrowWindowUiTests,
                       SystemSummaryUiTests, ExitUiTests)
```

## Sensor model (Core/Models/Sensors.cs)

```csharp
public enum HardwareKind { System, Cpu, Gpu, Memory, Motherboard, Controller, Storage, Network, Battery, Cooler, PowerSupply }
public enum SensorKind { Temperature, Load, Clock, Power, Voltage, Current, Fan, Flow, Control, Level, Data, SmallData, Throughput,
                         Energy, Frequency, Factor, TimeSpan, Humidity, Noise }
// base units: °C, %, MHz, W, V, A, RPM, L/h, %, %, GB, MB, B/s, mWh, Hz, ×, s, %, dBA
public enum SensorRole { None, CpuTemperature, CpuLoad, CpuPower, CpuClock, GpuTemperature, GpuLoad, GpuPower, GpuMemoryLoad, MemoryLoad,
                         MemoryUsed, DriveTemperature, DriveActivity, NetworkDownload, NetworkUpload, BatteryCharge, BatteryPower, FanSpeed,
                         SystemPower, MotherboardTemperature }

public sealed record HardwareInfo(string Key, string Name, HardwareKind Kind, string? ParentKey = null);
public sealed record SensorInfo(string Key, string HardwareKey, string Name, SensorKind Kind, SensorRole Role = SensorRole.None,
                                int Order = 0);
public sealed record SensorCatalog(IReadOnlyList<HardwareInfo> Hardware, IReadOnlyList<SensorInfo> Sensors, long Version);
public readonly record struct SensorStats(double Current, double Minimum, double Maximum, double Average, long Count);
public enum SourceState { Full, Limited, Unavailable }
public sealed record SourceStatus(string SourceName, SourceState State, string Message, string? Hint = null);
/// one tick: the catalog (unchanged reference between ticks unless hardware changed), the stats of every sensor that had a value
public sealed record SensorSnapshot(DateTimeOffset Time, SensorCatalog Catalog, IReadOnlyDictionary<string, SensorStats> Stats,
                                    SourceStatus Status);
```

Sensor keys are stable per computer: LibreHardwareMonitor's identifier on Windows (`/amdcpu/0/temperature/2`), `smc/TC0P`,
`hid/PMU tdie1`, `ioreport/cpu-power`, `mach/cpu/load/total` … on macOS, `demo/...` for the demo. A **role** marks the few sensors that mean
the same on every computer (the first CPU package temperature is `CpuTemperature`); alerts and the device tiles use roles, so they work on
every computer.

```csharp
public interface ISensorSource : IDisposable
{
    SourceStatus Status { get; }
    SensorCatalog Discover();                       // hardware + sensors; called at start and whenever Poll says the catalog changed
    bool Poll(IDictionary<string, double> values);  // fills the current values (base units); false = hardware changed, discover again
}
```

## Business (static)

- **SensorHub**: `Start(ISensorSource? source = null)`, `Stop()`, `Interval` (from settings, 250–10 000 ms, default 1 000), `Current`
  (SensorSnapshot), `event Updated(SensorSnapshot)` (raised on a background thread; the UI posts), `ResetStatistics()`,
  `History(string key)` → `IReadOnlyList<(DateTimeOffset Time, double Value)>` (ring buffer of the last `HistoryMinutes`, default 10),
  `UseSourceForTests(ISensorSource)`. Polls on its own thread (never the UI thread); a throwing source is logged and retried, never crashes.
- **SensorFormat**: `Value(SensorInfo, double)` → "54 °C" / "129 °F", "4.812 MHz", "65,3 W", "1,250 V", "1.250 U/min", "12,4 MB/s",
  "45 %", "15,9 GB" – German culture, sensible decimals per kind; `Unit(SensorKind)`; `ToBase/FromBase` for thresholds in °F.
- **SensorPreferenceService**: custom name, hidden, favourite (compact view + overview), order of favourites, "im Infobereich" (≤ 4),
  per sensor key; stored in the synced `SensorPreferences` of this computer.
- **LogService**: `Start(LogOptions)` / `Stop()` / `IsRunning` / `Current` (the running session); writes CSV (`;` separator, `,` decimal
  comma optional, UTF-8 BOM, header: Zeit + "<Hardware> – <Sensor> [Unit]" + "Zeit (UTC)"; the local time and the UTC moment with
  milliseconds) into the logs folder at its own interval; on stop the
  `LogSession` entity gets its statistics (per sensor min/max/avg) and the sample count. `ReadSamples(LogSession)` reads a log back (also
  one that came from another computer through the cloud). List/search/sort/delete (CRUD with validation), export (copy CSV to a path).
  Auto start with the app (setting). A file limit (setting, default 200 MB per log) ends a log cleanly.
- **AlertService**: CRUD of `AlertRule` with validation; `Evaluate(SensorSnapshot)` called by the hub: a rule fires when its sensor (by
  key, or by role on any computer) stays above/below the threshold for `DurationSeconds`; then `event Fired(AlertEvent)` (the app notifies),
  optional "Protokoll starten"; it rearms after it was back for `DurationSeconds` and not before `CooldownMinutes`.
- **ComputerService**: this computer's id (stable: a hash of the machine id – Windows MachineGuid, macOS IOPlatformUUID), its
  `ComputerEntry` (name, system, summary, the role values, last seen, app version) written every `ShareStatusMinutes` (setting: aus, 1, 5,
  15; default 5) when connected; the list of the account's computers for the page "Geräte".
- **SystemInfoService**: `Get()` (cached; `Refresh()`; `TryGet()` / `GetAsync()` never block the UI thread) → `SystemSummary` (Cpu, Gpus,
  Memory + modules, Motherboard + BIOS, Drives, Displays, NetworkAdapters, Battery, Os). Windows: no WMI (it breaks when trimmed) and no rights
  – the registry, GetLogicalProcessorInformationEx, the SMBIOS tables through LHM, SetupAPI + the drivers' keys, drive IOCTLs,
  QueryDisplayConfig, GetIfTable2, the battery IOCTL; macOS: sysctl + IORegistry + `system_profiler -json` (45 s timeout).
- **SensorServiceManager** (Windows): the state of the sensor service and of the PawnIO driver; install / update / remove through
  `ElevationService` (UAC, `ThixSense.exe --elevated <job.json> <sha256 of the job>`); the service binary goes to `%ProgramFiles%\ThixSense\Sensordienst\`
  (writable for administrators only – never run a SYSTEM service from a folder the user can write).

## Entities (SQLite `sense.db`, synced through the general sync of MatCloud, app `sense`)

`SenseEntity` (Id, CreateDate, UpdateDate, SyncState [JsonIgnore]) – relational rules as in every Thix app (PascalCase, `Id`, `CreateDate`,
`CreateUserId`, `UpdateDate`, `UpdateUserId`, `UpdateState` 0 deleted / 1 created / 2 updated; tombstones until the cloud has them).

| Entity | Collection | Key | Written by | Content |
|---|---|---|---|---|
| `AlertRule` | `alerts` | GUID | any device | Name, SensorKey (or empty) + Role, SensorName, Kind (unit of the threshold), ComputerId (null = every computer), Comparison (Above/Below), Threshold (base unit), DurationSeconds, CooldownMinutes, Notify, StartLog, IsEnabled |
| `LogSession` | `logs` | GUID | the logging computer | Name, Note, ComputerId, ComputerName, Start, End, IntervalMs, SampleCount, Sensors (key, name, hardware, kind, min/max/avg), FileName [JsonIgnore, local], Samples (gzip+base64 CSV when the gzip is ≤ `LogService.MaxSyncedSampleBytes` = 1 300 000 bytes and the whole record fits `SyncContract.MaxDataLength` (2 000 000 characters), else null: "nur auf <Computer>") |
| `ComputerEntry` | `computers` | computer id | that computer | Name, Os, Model, Cpu, Gpu, MemoryGb, Summary (SystemSummary), Values (role → value, unit), LastSeen, AppVersion |
| `SensorPreferences` | `preferences` | computer id | that computer | per sensor key: CustomName, IsHidden, IsFavorite, FavoriteOrder, ShowInTray; compact view options |

The history of values is never synced (only logs). No secret, no path of this computer goes to the cloud.

## Pages

- **Übersicht**: tiles (TilePanel/StatTile) for CPU, GPU, Arbeitsspeicher, Laufwerke, Netzwerk, Akku (only the hardware this computer
  has), each with the role values and a sparkline; below the favourites; an InfoBar when the source reads less than everything (the source's
  message and hint – e.g. Windows without the sensor service – with the action "Einstellungen › Sensoren").
- **Sensoren**: the HWiNFO table: toolbar (search, filter Hardware / Art, "Nur Favoriten", "Ausgeblendete zeigen", Sortierung), grouped by
  hardware (collapsible), columns Sensor | Aktuell | Minimum | Maximum | Durchschnitt (+ sparkline), "Kompakt" density toggle; actions
  below: "Statistik zurücksetzen", "Protokoll starten/stoppen", "Kompaktansicht". A row opens the sensor detail: its value with minimum,
  maximum and average, tabs Verlauf (chart of the history) | Einstellungen (name, favourite, tray, hidden) | Warnungen (the rules that watch
  it); the button "Warnung anlegen" creates an alert for this sensor.
- **System**: the summary in tabs Übersicht | Prozessor | Grafik | Speicher | Mainboard | Laufwerke | Netzwerk | Betriebssystem | Akku (only
  those with data; MatFacts), "Bericht kopieren" / "Bericht speichern …" (text report), "Neu einlesen".
- **Protokolle**: list (toolbar: search, filter Computer, sort), the running log on top as a card; actions "Protokoll starten …" (LogStartForm:
  name, note, sensors – all not hidden, the favourites or chosen hardware –, interval), "Öffnen", "Ordner öffnen"; detail = LogForm with tabs
  Diagramm (choose up to eight sensors, one line chart per unit, a drag zooms) | Statistik (table) | Allgemein (name, note) – Speichern,
  Zurück, "CSV exportieren …", gap, Löschen.
- **Warnungen**: list + AlertForm (sensor picker by role or by sensor of this computer, comparison, threshold in the shown unit, duration,
  cooldown, actions) – Speichern, Zurück, gap, Löschen.
- **Geräte**: the computers of the account (only when connected; else a hint to connect), each with last seen and role values; detail
  with the summary tabs. Remove a computer (delete its entry).
- **Einstellungen**: tabs Allgemein (Erscheinungsbild, Einheit °C/°F, Abfrageintervall, Verlauf in Minuten, Autostart, Start im
  Infobereich, Kompaktansicht beim Start, Bei Warnungen benachrichtigen) | Kompaktansicht | Infobereich (macOS: Menüleiste) | Protokolle
  (Ordner, Intervall, Dezimaltrennzeichen, Größenlimit, beim Start protokollieren) | Sensoren (Quelle, Status, Windows: Sensordienst + PawnIO
  einrichten/aktualisieren/entfernen) | Cloud (sign-in, Status teilen) | Updates | Erweitert.

## Compact view

`CompactWindow`: small, borderless, rounded, always on top (setting), opacity 60–100 %, remembers its position (the size is the setting
Klein / Mittel / Groß), drag anywhere, the favourite sensors (name, value, optionally minimum/maximum and the hardware, a sparkline; colour by
DataColors) in 1–3 columns, right click: Hauptfenster öffnen, Größe, Spalten, Grafiken, Minimum und Maximum, Hardware zeigen, Immer im
Vordergrund, Schließen. Opened from the title bar, the sensors page, the tray, Ctrl/Cmd+K and at start (setting). Several screens: keeps on a
visible screen.

## Platform notes

- Windows: LibreHardwareMonitorLib (MPL-2.0) – in process for what needs no rights (loads, GPU via NVAPI/ADL/D3DKMT, memory, network,
  battery); CPU power and clocks from Windows' own counters (Energy Meter, "Actual Frequency") and the drives from IOCTLs (temperature, NVMe
  health, activity), both under LHM's keys; everything else (CPU temperatures, voltages, SuperIO fans, SMART) through the sensor service
  (LocalSystem, PawnIO driver) over the pipe `ThixSense.Sensors` (protocol version in every message; an older service → in process + hint
  "Sensordienst aktualisieren", a newer one → in process + hint "ThixSense aktualisieren").
- macOS: no rights needed: IOKit AppleSMC (temperatures, fans, power keys), IOHIDEventSystemClient (Apple Silicon temperatures),
  IOReport (CPU/GPU/ANE/DRAM power and frequencies), host_processor_info / host_statistics64 (load, memory), the IFMIB counters of sysctl
  net.link.generic (network – not getifaddrs: its 32-bit counters wrap), AppleSmartBattery (battery), IOBlockStorageDriver statistics (disk
  activity), IOAccelerator PerformanceStatistics (GPU). Every native call guarded: a missing service yields fewer sensors, never a crash (CI
  runs in a VM: no temperatures, fans or power there).
- Tests and snapshots never touch real sensors (except one macOS-only test that discovers and polls the real source): `DemoSensorSource`
  (deterministic, pinned clock) – a desktop "ANNA-PC" (AMD Ryzen 9 7950X, NVIDIA GeForce RTX 4080, 64 GB DDR5, two NVMe, Ethernet) and a
  MacBook variant with battery.
