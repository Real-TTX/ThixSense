# ThixSense – API of the business layer

The public surface of `src/ThixSense.Core` that the UI codes against (state of this round: the skeleton). One line per member: what it
is and what it means. All business classes are **static**; they check values **and permissions** themselves and throw
`BusinessException(message, field)` (German message; `Field` names the input – the forms show it at the `MatFormField` whose
`FormErrors.Field` is that name). Values are always in the **base unit** of their kind (`SensorUnits.BaseUnit`); only `SensorFormat`
converts for people. Events come on any thread – the UI posts (`Ui.Post`). Members marked *(tests)* are `internal` (InternalsVisibleTo
ThixSense and ThixSense.Tests). Marked *in work*: the signature is final, the implementation follows.

## Models (`ThixSense.Core.Models`)

### Sensors.cs
- `enum HardwareKind` – System, Cpu, Gpu, Memory, Motherboard, Controller, Storage, Network, Battery, Cooler, PowerSupply.
- `enum SensorKind` – Temperature (°C), Load (%), Clock (MHz), Power (W), Voltage (V), Current (A), Fan (RPM), Flow (L/h), Control (%), Level (%), Data (GB), SmallData (MB), Throughput (B/s), Energy (mWh), Frequency (Hz), Factor (×), TimeSpan (s), Humidity (%), Noise (dBA).
- `enum SensorRole` – the sensors that mean the same on every computer (None, CpuTemperature, CpuLoad, CpuPower, CpuClock, GpuTemperature, GpuLoad, GpuPower, GpuMemoryLoad, MemoryLoad, MemoryUsed, DriveTemperature, DriveActivity, NetworkDownload, NetworkUpload, BatteryCharge, BatteryPower, FanSpeed, SystemPower, MotherboardTemperature); at most one sensor per role in a catalog.
- `record HardwareInfo(Key, Name, Kind, ParentKey?)` – one piece of hardware; `ParentKey` = the hardware it sits on (SuperIO → mainboard).
- `record SensorInfo(Key, HardwareKey, Name, Kind, Role = None, Order = 0)` – one sensor; `Key` is stable on this computer, `Order` sorts within its hardware.
- `record SensorCatalog(Hardware, Sensors, Version)` – what a source found; same reference between ticks unless the hardware changed (then `Version` grows).
  - `SensorCatalog.Empty` – no hardware, no sensors.
  - `Find(key)` – the sensor of a key or null. `FindRole(role)` – the sensor with a role or null. `FindHardware(key)` – the hardware or null. `SensorsOf(hardwareKey)` – the sensors of one hardware in their order.
- `record struct SensorStats(Current, Minimum, Maximum, Average, Count)` – statistics since start or the last reset.
  - `SensorStats.First(value)` – the stats of one value. `Add(value)` – the stats with one more value (running average).
- `record SensorValue(Value, Kind)` – a value in the base unit of its kind (ComputerEntry.Values).
- `enum SourceState` – Full, Limited (some sensors missing, e.g. Windows without the sensor service), Unavailable.
- `record SourceStatus(SourceName, State, Message, Hint?)` – the source's state in words; `Hint` says what would help.
- `record SensorSnapshot(Time, Catalog, Stats, Status)` – one tick of the hub; `Stats` = key → SensorStats of every sensor that had a value.
  - `SensorSnapshot.Empty` – before the first tick (status "Keine Sensorquelle"). `StatsOf(key)` – stats or null. `ValueOf(key)` – current value or null. `ValueOf(role)` – current value of the role's sensor or null.
- `static SensorUnits.BaseUnit(kind)` – "°C", "%", "MHz", "W", "V", "A", "RPM", "L/h", "GB", "MB", "B/s", "mWh", "Hz", "×", "s", "dBA".

### SystemSummary.cs (every part optional, nothing identifying: no serial, no MAC, no path)
- `record SystemSummary { Os, Computer, Cpu, Gpus, Memory, Motherboard, Drives, Displays, NetworkAdapters, Battery }` – `SystemSummary.Empty`.
- `record OsSummary(Name, Version?, Build?, Architecture?, InstallDate?, Uptime?)`.
- `record ComputerSummary(Name, Model?, Manufacturer?)`.
- `record CpuSummary { Name, Vendor, Cores, Threads, PerformanceCores, EfficiencyCores, Packages, BaseClockMhz, MaxClockMhz, L1CacheKb, L2CacheKb, L3CacheKb, Socket, Features }`.
- `record GpuSummary(Name, Vendor?, MemoryBytes?, DriverVersion?, DriverDate?)`.
- `record MemorySummary { TotalBytes, Type, Modules }`, `record MemoryModuleSummary(Slot?, SizeBytes, SpeedMts?, Type?, Manufacturer?, PartNumber?)`.
- `record MotherboardSummary(Manufacturer?, Product?, BiosVendor?, BiosVersion?, BiosDate?)`.
- `enum DriveKind` – Unknown, Ssd, Hdd, Nvme; `record DriveSummary(Model, SizeBytes, Interface?, Kind)`.
- `record DisplaySummary(Name, Width?, Height?, RefreshHz?)`.
- `enum NetworkKind` – Other, Ethernet, WiFi, Bluetooth, Virtual; `record NetworkAdapterSummary(Name, Kind, SpeedBitsPerSecond?)`.
- `record BatterySummary(DesignCapacityMwh?, FullChargeCapacityMwh?, Cycles?, Chemistry?)` – `HealthPercent` = full / design in % (null when unknown).

### Entities.cs (SQLite `sense.db`, each kind one collection of the general sync, app `sense`)
- `enum SyncState` – Synced, Pending (goes to the cloud), LocalOnly (refused by the cloud).
- `abstract record SenseEntity { Id (Guid), CreateDate, UpdateDate, SyncState [JsonIgnore] }`.
- `enum AlertComparison` – Above, Below.
- `record AlertRule : SenseEntity` (`alerts`) – Name, SensorKey (empty = by role), Role, SensorName (shown where the sensor is unknown), Kind (unit of the threshold), ComputerId (null = every computer), Comparison, Threshold (base unit), DurationSeconds (10), CooldownMinutes (15), Notify (true), StartLog, IsEnabled (true).
- `record AlertInput` – what the alert form sends (same fields as AlertRule without the entity fields).
- `record LoggedSensor(Key, Name, Hardware, Kind, Minimum, Maximum, Average)` – a sensor of a log with its statistics over the log.
- `record LogSession : SenseEntity` (`logs`) – Name, Note, ComputerId, ComputerName, Start, End (null = open), IntervalMs, SampleCount, Sensors, FileName ([JsonIgnore]: the CSV on this computer, "" elsewhere), Samples (gzip+base64 CSV ≤ 1.5 MB, else null = "nur auf &lt;Computer&gt;"); `IsOpen` (End is null), `Duration`.
- `record ComputerEntry : SenseEntity` (`computers`, Id = computer id) – Name, Os, Model, Cpu, Gpu, MemoryGb, Summary, Values (role → SensorValue), LastSeen, AppVersion.
- `record SensorPreference { CustomName, IsHidden, IsFavorite, FavoriteOrder, ShowInTray }` – `IsDefault` (nothing set: not stored).
- `record CompactOptions { ShowMinMax, ShowHardwareName, Columns (1–3) }` – what the compact view shows.
- `record SensorPreferences : SenseEntity` (`preferences`, Id = computer id) – Sensors (key → SensorPreference), Compact.

### AppSettings.cs (settings.json of this computer)
- `enum ThemeChoice` – System, Light, Dark. `enum TemperatureUnit` – Celsius, Fahrenheit. `enum CompactSize` – Small, Medium, Large.
- `record AppSettings` – Theme, TemperatureUnit, PollingIntervalMs (1000; 250–10 000), HistoryMinutes (10; 1–120), StartInTray (true), OpenCompactAtStart, Compact, Tray, Logging, ShareStatusMinutes (5; 0/1/5/15), NotifyAlerts (true), CheckForUpdates, InstallUpdatesAutomatically, WindowWidth, WindowHeight, IsSidebarCollapsed, SensorTable, LogFiles (log id → CSV path on this computer), Cloud.
- `record SensorTableSettings` – CollapsedHardware (keys of the folded hardware groups of the sensor table), IsCompact (tight rows); remembered by the app.
- `record CompactWindowSettings` – AlwaysOnTop (true), Opacity (0.92; 0.6–1), Size (Medium), ShowGraphs (true), X?, Y? (null = not placed).
- `record TraySettings` – ShowValueIcons.
- `record LoggingSettings` – Folder ("" = data folder/sensor-logs), IntervalMs (2000; 250–60 000), DecimalComma (true), MaxFileMegabytes (200; 10–4 000), StartAtLaunch.
- `record CloudSettings` – ServerUrl, UserName, DisplayName, DeviceName, DeviceId, LastRevision, ProtectedToken; `IsConnected`.

## Sensors (`ThixSense.Core.Sensors`)
- `interface ISensorSource : IDisposable` – `Status` (how much it can read), `Discover()` (catalog; at start and after Poll returned false), `Poll(values)` (fills key → base value; false = hardware changed). Called only from the hub's thread.
- `class NullSensorSource` – no sensors; `Status` = Unavailable "Keine Sensorquelle" (`NoSourceMessage`) with a hint to `--demo`.
- `enum DemoComputer` – Desktop ("ANNA-PC": Ryzen 9 7950X, RTX 4080, X670E-E + NCT6799D, 64 GB, two NVMe, I226-V), MacBook ("ANNAS-MACBOOK": M3 Pro, 18 GB, SSD, Wi-Fi, battery).
- `class DemoSensorSource(computer = Desktop, clock = AppClock.UtcNow)` – deterministic simulation (values = function of the time); `Computer`, `ComputerName`, `Summary` (its SystemSummary), `Status` (Full, "Beispielrechner … (simuliert)"), `DiscoverCount`, `static NameOf(computer)`. Keys start with `demo/`.
- `static SensorSources` – `DemoArgument` ("--demo"), `DemoVariable` ("THIXSENSE_DEMO"), `IsDemoRequested(args)` (argument or variable 1/true), `Create(demo)` (DemoSensorSource, else the platform source – today NullSensorSource; *in work*: LibreHardwareMonitor + sensor service on Windows, IOKit/IOReport on macOS).

## Business (`ThixSense.Core.Business`)

### SensorHub
- `MinIntervalMs` / `MaxIntervalMs` – 250 / 10 000.
- `event Updated(SensorSnapshot)` – after every tick, on the polling thread.
- `Current` – the last snapshot (`SensorSnapshot.Empty` before the first tick).
- `Source` – the source read now (null = stopped). `IsRunning` – the polling thread runs.
- `Interval` – the polling interval from the settings (clamped). `HistoryWindow` – how far `History` reaches (setting HistoryMinutes).
- `Start(source = null)` – stops a running hub, takes the source (null = `SensorSources.Create(false)`), starts the polling thread; stats and history start anew.
- `Stop()` – ends the thread, disposes the source, Current = Empty.
- `ResetStatistics()` – min/max/avg/count start anew from the current values (history stays); raises `Updated`.
- `History(key)` – `(Time, Value)` of the last `HistoryWindow`, oldest first (empty for an unknown key).
- `UseSourceForTests(source)` – takes the source without a thread. `PollOnceForTests()` *(tests, snapshots)* – one tick now on this thread, returns its snapshot.
- Behaviour: a throwing source → logged, Status Unavailable "Die Sensorquelle antwortet nicht: …", discovered and polled again at the next tick; Poll = false → Discover + one more Poll; sensors gone lose their stats and history. After every tick `AlertService.Evaluate`.

### SensorFormat
- `German` – the de-DE culture.
- `Value(SensorInfo, value)` / `Value(kind, value)` – "54 °C" ("129 °F" with the setting), "4.812 MHz", "65,3 W", "1,250 V", "1.250 U/min", "12,4 MB/s", "45 %" ("4,5 %" below 10), "15,9 GB" ("2,00 TB" from 1024 GB), "9.600 MB" ("10,0 GB" from 10 240 MB), "1,50 A", "212 ×", "2 Std. 5 Min."; "–" for NaN.
- `Value(kind, value, unit)` – the same with an explicit TemperatureUnit.
- `ValueScaled(kind, value, reference)` – the value in the unit `reference` is shown in, so that current, minimum, maximum and average of a row share one unit ("0,4 MB/s" beside "120,3 MB/s"; GB/TB, MB/GB); other kinds as `Value`.
- `Number(kind, value, unit)` – only the number ("54", "65,3"), for columns whose header has the unit.
- `Unit(kind)` / `Unit(kind, unit)` – the shown unit: "°C"/"°F", "U/min" for fans, else the base unit (throughput "B/s").
- `ToBase(kind, shown)` / `ToBase(kind, shown, unit)` – a typed value (°F) into the base unit (°C); other kinds unchanged.
- `FromBase(kind, value)` / `FromBase(kind, value, unit)` – base value into the shown unit.
- `Rate(bytesPerSecond)` – "512 B/s", "1,5 KB/s", "12,4 MB/s", "2,4 GB/s" (1 KB = 1024 B).
- `Duration(seconds)` – "45 s", "12 Min.", "2 Std. 5 Min.".
- `KindName(kind)` – "Temperatur", "Auslastung", "Takt", "Leistung", "Spannung", "Strom", "Lüfter", … 
- `HardwareKindName(kind)` – "Prozessor", "Grafikkarte", "Arbeitsspeicher", "Mainboard", "Controller", "Laufwerk", "Netzwerk", "Akku", …
- `RoleName(role)` – "CPU-Temperatur", "GPU-Last", "Akkuladung", … ("" for None).
- `KindOf(role)` – the kind of a role's sensors (the unit of an alert by role).

### AlertService
- `record AlertEvent(Rule, Sensor, Value, Time)` – a rule that fired, with the sensor of this computer and its value.
- `MaxNameLength` (100), `MaxDurationSeconds` (3600), `MaxCooldownMinutes` (1440).
- `event Fired(AlertEvent)` – on the hub's thread (the app notifies when `Rule.Notify` and the setting NotifyAlerts).
- `List()` – every rule by name. `Get(id)` – one rule or null.
- `ActiveRules()` – ids of the rules that are fired now (value still beyond).
- `Create(AlertInput)` / `Update(id, AlertInput)` – validated (fields Name, SensorKey, Threshold, DurationSeconds, CooldownMinutes); a rule by role (SensorKey empty) takes `Kind = KindOf(Role)`; synced.
- `Delete(id)` – tombstone until the cloud has it.
- `ToInput(rule)` – the form's values of a rule.
- `AppliesHere(rule)` – ComputerId null or this computer.
- `SensorOf(rule, catalog)` – the watched sensor here: by key, else (key empty) by role; null when this computer has none.
- `RulesFor(sensor, catalog)` – the rules of this computer that watch the sensor (by key or by role), by name (the sensor's tab "Warnungen").
- `Describe(rule)` – "CPU-Temperatur über 90 °C für 10 s".
- `Evaluate(snapshot)` – called by the hub after each tick: fires after DurationSeconds beyond the threshold, rearms after DurationSeconds back, not again before CooldownMinutes; StartLog starts a log when none runs.
- `ResetForTests()` *(tests)*.

### LogService
- `record LogOptions { Name, Note, SensorKeys (empty = every sensor not hidden), IntervalMs?, DecimalComma? }` – null = the settings.
- `record LogSeries(Sensor, Values)` – values of one sensor (NaN = no value). `record LogSamples(Times, Series)` – `LogSamples.Empty`.
- `MaxNameLength` (100), `MaxNoteLength` (2000), `MaxSyncedSampleBytes` (1 500 000).
- `event RunningChanged(LogSession?)` – a log started (the session) or stopped (null).
- `IsRunning` – a log runs. `Current` – the running log with its sample count so far, or null.
- `List(search = null, computerId = null)` – logs newest first; search in name, note, computer; FileName filled for this computer's files.
- `Get(id)` – one log (with FileName) or null.
- `Start(options = null)` – policy DisableLogging, one at a time, sensors of `SensorHub.Current.Catalog` (none → error); writes `ThixSense_<computer>_<date_time>.csv` into `SettingsService.SensorLogFolder()`; a sample per hub tick when the interval has passed; ends itself at the size limit.
- `Stop()` – ends the running log: End, SampleCount, per-sensor min/max/avg, Samples (packed when ≤ 1.5 MB); returns it or null.
- `Update(id, name, note)` – fields Name, Note.
- `Delete(id)` – a running log must be stopped first; deletes its CSV here; tombstone.
- `ReadSamples(session)` – from the CSV here, else from `Samples`; `LogSamples.Empty` when neither.
- `HasSamples(session)` – whether ReadSamples finds something on this computer.
- `EnsureFolder()` – the log folder (`SettingsService.SensorLogFolder()`), made when missing ("Ordner öffnen").
- `Export(session, targetPath)` – writes the CSV (UTF-8 BOM); field ExportPath (also when the file cannot be written); error "liegen nur auf &lt;Computer&gt;" without samples.
- `StartWithApp()` – at app start: open logs of this computer get their End; StartAtLaunch starts a log with the first snapshot that has sensors.
- CSV: `;` separator, decimal comma optional, UTF-8 with BOM, header `Zeit;<Hardware> – <Sensor> [Unit]…`, time `yyyy-MM-dd HH:mm:ss` (local), values base unit with up to 3 decimals.
- `ForgetFile(id)`, `BuildCsv(sensors, samples, decimalComma)`, `Pack(csv)` *(internal: sync, sample data)*.

### ComputerService
- `ThisComputerId` – GUID from SHA-256("ThixSense:" + machine id) (Windows MachineGuid, macOS IOPlatformUUID; computer name as fallback).
- `IsSharing` – connected, ShareStatusMinutes > 0, no policy DisableStatusSharing/DisableCloud.
- `List()` – the account's computers this computer knows (this one first, then by name). `Get(id)` – one or null.
- `BuildThisComputer()` – this computer's ComputerEntry now (summary from SystemInfoService, role values from SensorHub.Current).
- `ShareNow()` – writes it when IsSharing (returns whether it wrote); the sync takes it up.
- `Delete(id)` – removes a computer's entry (policy DisableCloud); it comes back when that computer writes again.
- `Start()` / `Stop()` – the timer that shares every ShareStatusMinutes (checked every 30 s).
- `UseComputerIdForTests(id)`, `IdFrom(machineId)` *(tests, sample data)*.

### SensorPreferenceService
- `MaxTraySensors` (4), `MaxCustomNameLength` (80).
- `Get()` – the SensorPreferences of this computer (empty ones when none).
- `Of(key)` – the SensorPreference of a sensor (defaults when none).
- `DisplayName(sensor)` – own name, else the source's name.
- `Favorites(catalog)` – the favourites present in the catalog, in their order.
- `TraySensors(catalog)` – at most four "im Infobereich", favourites' order first.
- `Set(key, preference)` – fields CustomName, ShowInTray (max 4); a new favourite goes last; a default preference is removed.
- `SetFavorite(key, isFavorite)` – shortcut of Set. `MoveFavorite(key, newIndex)` – reorders the favourites.
- `SetCompact(CompactOptions)` – field Columns (1–3).
- `ResetForTests()` *(tests)*.

### SystemInfoService
- `Get()` – the SystemSummary (cached; a fixed one when set). *In work*: WMI + LHM (Windows), sysctl + system_profiler (macOS); today OS, computer name, processor name, threads, memory.
- `Refresh()` – reads again.
- `Report(summary)` – German plain-text report ("Bericht kopieren / speichern").
- `UseSummary(summary?)` – a fixed summary (demo, tests, snapshots); null = read the system.

### SensorServiceManager (Windows) – *in work*
- `enum SensorServiceState` – NotSupported, NotInstalled, Stopped, Running, Outdated. `record SensorServiceStatus(Service, IsDriverInstalled, Version?, Message)`.
- `ServiceName` / `PipeName` ("ThixSense.Sensors"), `ProtocolVersion` (1), `ServiceArgument` ("--sensor-service"), `IsSupported` (Windows), `ServiceFolder` (%ProgramFiles%\ThixSense\Sensordienst).
- `GetStatus()` – never throws; today NotInstalled "noch in Arbeit" (NotSupported on macOS).
- `InstallAsync(exe)`, `UpdateAsync(exe)`, `RemoveAsync(exe)`, `RemoveDriverAsync(exe)` – policy DisableSensorService; today a BusinessException "in Arbeit".

### ElevationService – *in work*
- `enum ElevatedJobKind` – InstallSensorService, UpdateSensorService, RemoveSensorService, InstallPawnIo, RemovePawnIo. `record ElevatedJob(Kind, SourceExecutable?)`, `record ElevatedResult(Success, Message)`.
- `HostArgument` ("--elevated"). `IsElevated` – this process has administrator rights.
- `RunAsync(job, exe)` – policy DisableSensorService; job JSON in the temp folder, `exe --elevated <job.json>` with UAC (runas) / osascript; refused UAC → BusinessException.
- `RunHost(jobFile)` – the elevated side (not wired into Program yet); writes `<job>.result.json`, exit 0 = success.
- `ForTests` *(tests)* – answers instead of UAC.

### SettingsService
- Limits: `MinPollingIntervalMs`/`MaxPollingIntervalMs` (250/10 000), `MinHistoryMinutes`/`MaxHistoryMinutes` (1/120), `MinLogIntervalMs`/`MaxLogIntervalMs` (250/60 000), `MinLogFileMegabytes`/`MaxLogFileMegabytes` (10/4 000), `MinCompactOpacity` (0.6), `ShareStatusChoices` (0, 1, 5, 15).
- `event Changed(AppSettings)` – after every save.
- `Get()` – the settings.
- `Update(change)` – policy LockConfiguration; validated (fields PollingIntervalMs, HistoryMinutes, CompactOpacity, ShareStatusMinutes, LogFolder, LogIntervalMs, LogMaxFileMegabytes); keeps Cloud, LogFiles and the compact position.
- `Remember(change)` – window size and folded menu (no lock).
- `RememberCompactPosition(x, y)` – the compact view's position (no lock).
- `RememberSensorTable(change)` – the folded groups and the density of the sensor table (no lock).
- `SensorLogFolder()` – the log folder (setting or data folder/sensor-logs).

### ReportService
- `SaveSystemReport(summary, targetPath)` – writes `SystemInfoService.Report(summary)` as UTF-8 text with BOM ("Bericht speichern …"); field ReportPath (no full path, or the file cannot be written).

### AccessPolicy (HKLM\SOFTWARE\Policies\ThixSense, macOS profile info.schmoldt.thixsense)
- `IsConfigurationLocked`, `IsCloudDisabled`, `AreUpdatesDisabled`, `IsLoggingDisabled`, `IsSensorServiceDisabled`, `IsStatusSharingDisabled` – the policies.
- `Names` – their names; `IsAnySet` – one of them is set.
- `EnsureConfigurationEditable()`, `EnsureCloudAllowed()`, `EnsureUpdatesAllowed()`, `EnsureLoggingAllowed()`, `EnsureSensorServiceAllowed()` – throw the German BusinessException of the policy.

### SyncService (unchanged from the scaffolding; app `sense`)
- `enum CloudState`, `record SyncStatus(State, Message, LastSync?)` – `IsConnected`.
- `event StatusChanged`, `Status`, `IsConnected`.
- `ConnectInBrowserAsync(serverUrl, deviceName, onCode, openAddress, ct)`, `ConnectAsync(serverUrl, userName, password, deviceName, ct)`, `ConnectFromLauncherAsync(ct)`, `DisconnectAsync()`.
- `Start()`, `Stop()`, `Kick()` (sync now), `NormalizeServerUrl(url)`.

### DataEvents
- `record DataChange(Kind, Id?, IsRemote)`; `event Changed(DataChange)` – every change of alerts, logs, computers, preferences (here or from the cloud).

### SampleData
- `DesktopId`, `MacBookId` – the ids of the demo computers. `Create()` – favourites, tray sensors, three alerts, two logs with samples and the MacBook's ComputerEntry (once per data folder; for snapshots, self test, tests).

### Unchanged scaffolding
AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle (setup, autostart, OTA updates) and the infrastructure
(SenseStore, SettingsStore, TokenStore, CloudClient, AppPaths, AppInfo, AppClock, Log, ProblemReports, ProcessRunner) keep their
interfaces; `AppPaths.DatabaseFile` is `sense.db`, `AppPaths.DefaultSensorLogDirectory` is `<data>/sensor-logs`, `AppPaths.LogDirectory` is the
diagnostic log of the program.
