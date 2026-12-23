# ThixSense – API of the business layer

The public surface of `src/ThixSense.Core` that the UI codes against. One line per member: what it
is and what it means. All business classes are **static**; they check values **and permissions** themselves and throw
`BusinessException(message, field)` (message in the language of the program – German or English, `CoreLanguage.T(de, en)`, MatDesign docs/LANGUAGES.md; `Field` names the input – the forms show it at the `MatFormField` whose
`FormErrors.Field` is that name). Values are always in the **base unit** of their kind (`SensorUnits.BaseUnit`); only `SensorFormat`
converts for people. Events come on any thread – the UI posts (`Ui.Post`). Members marked *(tests)* are `internal` (InternalsVisibleTo
ThixSense and ThixSense.Tests).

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
- `record struct SensorStats(Current, Minimum, Maximum, Average, Count)` – statistics since start or the last reset; `Current` is NaN when the sensor gave no value in the last tick (the source left it out or failed) – minimum, maximum and average stay.
  - `SensorStats.First(value)` – the stats of one value. `Add(value)` – the stats with one more value (running average). `None` – no value yet (all NaN, count 0). `HasCurrent` – the sensor gave a value in the last tick. `WithoutCurrent()` – the same stats with Current NaN.
- `record SensorValue(Value, Kind)` – a value in the base unit of its kind (ComputerEntry.Values).
- `enum SourceState` – Full, Limited (some sensors missing, e.g. Windows without the sensor service), Unavailable.
- `record SourceStatus(SourceName, State, Message, Hint?)` – the source's state in words; `Hint` says what would help.
- `record SensorSnapshot(Time, Catalog, Stats, Status)` – one tick of the hub; `Stats` = key → SensorStats of every sensor that had a value since the start (or reset) – `Current` NaN for one without a value in this tick; `Status` = the source's status after this tick's calls.
  - `SensorSnapshot.Empty` – before the first tick (status "Keine Sensorquelle"). `StatsOf(key)` – stats or null. `ValueOf(key)` – the value in this tick or null (none yet, or none now – never a stale value). `ValueOf(role)` – the same for the role's sensor.
- `static SensorUnits.BaseUnit(kind)` – "°C", "%", "MHz", "W", "V", "A", "RPM", "L/h", "GB", "MB", "B/s", "mWh", "Hz", "×", "s", "dBA".

### SystemSummary.cs (every part optional, nothing identifying: no serial, no MAC, no path)
- `record SystemSummary { Os, Computer, Cpu, Gpus, Memory, Motherboard, Drives, Displays, NetworkAdapters, Battery }` – `SystemSummary.Empty`.
- `record OsSummary(Name, Version?, Build?, Architecture?, InstallDate?, Uptime?)` – `Uptime` = how long the system ran when the summary was read (or shared); init `BootTime?` (UTC; SystemInfoService sets it from the uptime the reader saw); `UptimeAt(moment)` – from BootTime when known, else Uptime.
- `record ComputerSummary(Name, Model?, Manufacturer?)`.
- `record CpuSummary { Name, Vendor, Cores, Threads, PerformanceCores, EfficiencyCores, Packages, BaseClockMhz, MaxClockMhz, L1CacheKb, L2CacheKb, L3CacheKb, Socket, Features }`.
- `record GpuSummary(Name, Vendor?, MemoryBytes?, DriverVersion?, DriverDate?)`.
- `record MemorySummary { TotalBytes, Type, Modules, Slots?, MaxBytes? }`, `record MemoryModuleSummary(Slot?, SizeBytes, SpeedMts?, Type?, Manufacturer?, PartNumber?) { Bank?, Ranks?, FormFactor?, RatedSpeedMts?, Voltage?, IsEcc? }` (Slots, MaxBytes and the module's properties in braces: Windows only, from the SMBIOS types 16 and 17).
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
- `record LogSession : SenseEntity` (`logs`) – Name, Note, ComputerId, ComputerName, Start, End (null = open), IntervalMs, SampleCount, Sensors, FileName ([JsonIgnore]: the CSV on this computer, "" elsewhere), Samples (gzip+base64 CSV when it packs to ≤ 1.3 MB and the whole record fits the cloud's 2 000 000 characters per item, else null = "nur auf &lt;Computer&gt;"); `IsOpen` (End is null), `Duration`.
- `record ComputerEntry : SenseEntity` (`computers`, Id = computer id) – Name, Os, Model, Cpu, Gpu, MemoryGb, Summary, Values (role → SensorValue), LastSeen, AppVersion.
- `record SensorPreference { CustomName, IsHidden, IsFavorite, FavoriteOrder, ShowInTray }` – `IsDefault` (nothing set: not stored).
- `record CompactOptions { ShowMinMax, ShowHardwareName, Columns (1–3) }` – what the compact view shows.
- `record SensorPreferences : SenseEntity` (`preferences`, Id = computer id) – Sensors (key → SensorPreference), Compact.

### AppSettings.cs (settings.json of this computer)
- `enum ThemeChoice` – System, Light, Dark. `enum TemperatureUnit` – Celsius, Fahrenheit. `enum CompactSize` – Small, Medium, Large.
- `record AppSettings` – Theme, Language ("de" / "en" / null = the system; the setting Sprache, takes effect at the next start), TemperatureUnit, PollingIntervalMs (1000; 250–10 000), HistoryMinutes (10; 1–120), MinimizeToTray (true; "Anwendung ins Tray minimieren": off = no tray icon, closing ends ThixSense), StartInTray (true; only with MinimizeToTray), OpenCompactAtStart, Compact, Tray, Logging, ShareStatusMinutes (5; 0/1/5/15), NotifyAlerts (true), CheckForUpdates, InstallUpdatesAutomatically, WindowX?, WindowY?, WindowWidth, WindowHeight, WindowMode (Normal | Maximized | FullScreen; the main window's MatWindowPlacement), IsSidebarCollapsed, SensorTable, LogFiles (log id → CSV path on this computer), Cloud.
- `record SensorTableSettings` – CollapsedHardware (keys of the folded hardware groups of the sensor table), IsCompact (tight rows); remembered by the app.
- `record CompactWindowSettings` – AlwaysOnTop (true), Opacity (0.92; 0.6–1), Size (Medium), ShowGraphs (true), X?, Y? (null = not placed; taken at the start only when the whole compact view lies on the screens connected now).
- `record TraySettings` – ShowValueIcons.
- `record LoggingSettings` – Folder ("" = data folder/sensor-logs), IntervalMs (2000; 250–60 000), DecimalComma (true), MaxFileMegabytes (200; 10–4 000), StartAtLaunch.
- `record CloudSettings` – ServerUrl, UserName, DisplayName, DeviceName, DeviceId, LastRevision, ProtectedToken; `IsConnected`.

## Sensors (`ThixSense.Core.Sensors`)
- `interface ISensorSource : IDisposable` – `Status` (how much it can read), `Discover()` (catalog; at start and after Poll returned false), `Poll(values)` (fills key → base value; false = hardware changed). Called only from the hub's thread.
- `class NullSensorSource` – no sensors; `Status` = Unavailable "Keine Sensorquelle" / "No sensor source" (`NoSourceMessage`, a property) with a hint to `--demo`.
- `enum DemoComputer` – Desktop ("ANNA-PC": Ryzen 9 7950X, RTX 4080, X670E-E + NCT6799D, 64 GB, two NVMe, I226-V), MacBook ("ANNAS-MACBOOK": M3 Pro, 18 GB, SSD, Wi-Fi, battery).
- `class DemoSensorSource(computer = Desktop, clock = AppClock.UtcNow)` – deterministic simulation (values = function of the time); `Computer`, `ComputerName`, `Summary` (its SystemSummary), `Status` (Full, "Beispielrechner … (simuliert)"), `DiscoverCount`, `static NameOf(computer)`. Keys start with `demo/`.
- `static SensorSources` – `DemoArgument` ("--demo"), `DemoVariable` ("THIXSENSE_DEMO"), `IsDemoRequested(args)` (argument or variable 1/true), `Create(demo)` (DemoSensorSource, else the platform source – Windows: `WindowsSensors.Create()`, macOS: `MacSensors.Create()`, elsewhere `NullSensorSource`).
- `static SensorsReport` – `Argument` ("--sensors-report"), `ServicePidArgument` ("--service-pid"); `Write(args)` – "ThixSense.exe --sensors-report &lt;file&gt; [--service-pid &lt;id&gt;] [--demo]" (no window): the platform source's status, catalog with roles and the values after two polls a second apart, the times of discovery and poll, then the system report as text and as JSON; exit 0 = sensors found, 1 = none, 2 = file not writable. `Build(source, polls, interval)` → (text, sensor count) – the report of any source.

### Windows (`ThixSense.Core.Sensors.Windows`)
- `static WindowsSensors` – `Create()` – the platform source (nothing opened yet: LibreHardwareMonitor opens at the first discovery on the hub's thread, 0.6–1.5 s; when it does not open it is tried again after 1, 2, 4, 8, then every 15 minutes); inside a test host `NullSensorSource` (tests never touch real sensors). The source reads LibreHardwareMonitor 0.9.6 in this process (loads, GPU, memory, real network adapters, battery, controllers; CPU power and clocks from the Energy Meter / "Actual Frequency" counters and the drives from IOCTLs – under LHM's own keys) and – when it answers – the sensor service on top (CPU temperatures, voltages, mainboard fans, SMART; same keys, the service's values win except the drives' activity and rates). Status: Full with the service and PawnIO; Limited without it ("Ohne Sensordienst: …", hint "Für CPU-Temperaturen, Spannungen und Lüfter den Sensordienst einrichten (Einstellungen › Sensoren)."), with an outdated service (hint "Sensordienst aktualisieren (Einstellungen › Sensoren)."), with a newer service ("… neuer als dieses ThixSense …", hint "ThixSense aktualisieren (Einstellungen › Updates)."), with a service that cannot read ("Der Sensordienst kann die Sensoren gerade nicht lesen (…)") or without PawnIO (hint "PawnIO einrichten …"); before the first discovery Limited "Sensoren werden gesucht …". The service is looked for at the first discovery (waited for) and every 30 s while missing (5 s after it broke off) – those later looks run in the background and are taken over at the next poll, so a poll never waits for the service. The drives are checked every 5 s: one that came, went or another drive under a number → Poll says "changed". A hard disk (seek penalty) is asked for temperature/SMART only while Windows has it powered up, when it read or wrote since it was last asked, at most every 60 s (it can spin down); in the service the same for LHM's "/hdd/N". A device or drive that fails at every poll is logged the first time, then every 60th time and when it works again.
- `CheckServiceSoon()` – the running source looks for the service at its next poll (SensorServiceManager calls it after every job).
- `ConsoleArgument` ("--console"); `RunService(args)` – "ThixSense.exe --sensor-service" under the service control manager (LocalSystem; its log in %ProgramFiles%\ThixSense\Sensordienst\logs), with "--console" the same host as a normal process (development); exit 0 (2 in a build without the service).
- Keys and names: LHM's identifiers ("/amdcpu/0/power/0", "/nvme/0/temperature/0", "/nic/%7B…%7D/throughput/8"); sensors ThixSense computes where LHM has none: "{cpu}/clock/average" (Intel), "{gpu}/load/memory" (used ÷ total), "{battery}/power/discharge" ("Entladeleistung") and "{battery}/power/charge" ("Ladeleistung", both W ≥ 0). The names are German on screen only in German (LHM's names and keys stay; in English the shown name is LHM's own, the names ThixSense builds are pairs: "Core 3", "Core 3 · Thread 2"): a table of the frequent ones ("CPU gesamt", "Paket", "CPU-Paket", "GPU-Kern", "GPU-Spannungswandler SoC", "D3D dedizierter Speicher belegt", "Belegt" …) and patterns ("CPU Core #3" → "Kern 3", "CPU Core #3 Thread #2" → "Kern 3 · Thread 2", "P-Core #1" → "P-Kern 1", "Core #1 (SMU)" → "Kern 1 (SMU)", "Core #1 (Effective)" → "Kern 1 (effektiv)", "Core (Tctl/Tdie)" → "Kern (Tctl/Tdie)"); rare names as LHM gives them ("D3D 3D"). When LHM took a CPU's threads for cores (more "CPU Core #n" loads than cores) the loads are named by Windows' topology "Kern k · Thread t" (logical processor = LHM index − 2; without the topology "Thread n"). The battery's power and current (LHM renames them "Charge …" / "Discharge …" at every update) are "Lade-/Entladeleistung" / "Lade-/Entladestrom", signed: positive while charging, negative while discharging. The drives' "Power On Hours" are a TimeSpan in seconds (hours × 3600); power cycles stay a Factor. "/ram" is listed before "/vram". Sensor types without a unit in the model (Timing, Conductivity) are left out.
- Roles: CpuTemperature "Core (Tctl/Tdie)" / "CPU Package" …; CpuLoad "CPU Total"; CpuPower "Package" / "CPU Package"; CpuClock "Cores (Average)"; GPU roles on a card with a die temperature ("GPU Core" / "GPU Hot Spot") first, then NVIDIA, AMD, Intel; Intel's integrated graphics last (an AMD APU's Radeon has no die temperature and goes after a Radeon card): "GPU Core" / "GPU Hot Spot" temperature – without one only the SoC ("GPU SoC" / "GPU VR SoC", shown "GPU-SoC"), never a voltage regulator, the memory, the liquid or the PLX bridge –, "GPU Core" load, "GPU Package" / "GPU Power" / "GPU PPT" / "GPU Core" power (none on an APU: its "GPU Core" power is the whole chip's), "GPU Memory" load; MemoryLoad/MemoryUsed of "/ram"; DriveTemperature/DriveActivity of the drive Windows runs from; NetworkDownload/NetworkUpload of the default route's adapter; BatteryCharge "Charge Level"; BatteryPower the discharging power "{battery}/power/discharge" (as on a Mac); FanSpeed = the first "CPU" fan of the mainboard; MotherboardTemperature "Motherboard"/"System"; SystemPower = the power supply's total.

## macOS (`ThixSense.Core.Sensors.Mac`, `ThixSense.Core.SystemInfo`)

No root, no entitlement, not sandboxed; P/Invoke only (CoreFoundation, IOKit with the private IOHID client, libIOReport, libSystem). The native
classes carry `[SupportedOSPlatform("macos")]`; the pure parts (decoding, tables, maths, parsing, catalog, roles, status) have no native call and are
tested on every system (`MacTests`). What has to be tried on a real Mac: `docs/MACOS-CHECKS.md`.

### MacSensors / the source
- `static MacSensors.Create()` – the macOS `ISensorSource` (internal `MacSensorSource`; cheap: it reads the machine at its first `Discover`, on the hub's thread). `SensorSources.Create(false)` calls it on macOS.
- Areas, each guarded (an exception is logged and turns only that area off after 3 in a row until the next discovery; nothing leaves `Poll`; a missing service, export or channel = fewer sensors): Mach (load, memory), SMC (temperatures, power, voltages, currents, fans), IOHID (Apple Silicon temperatures), IOReport (Apple Silicon power and clocks; not in a VM), IOAccelerator (GPU), IOBlockStorageDriver (disks), IFMIB (network), AppleSmartBattery.
- Cadence: every tick Mach, SMC (unnamed keys every 5th tick when one SMC tick takes > 20 ms), IOHID, one IOReport delta, GPU, disk and network counters (rates = delta ÷ real elapsed time, Stopwatch taken right after reading; a wrapped counter is counted, a reset one gives no value); the battery every 5 s (the ticks between repeat its values); the network names (system_profiler SPNetworkDataType) in the background 10 s after the start, every 10 min and after an interface came or went. Counter baselines (Mach ticks, disk and network bytes, the IOReport sample) stay over a new discovery (`CounterWindow<T>`): a window shorter than 100 ms – the second poll of a tick after the hardware changed – keeps the baseline and repeats the values of the last full window; a new disk or interface has rates from its second poll on. A tick gap > 30 s on CLOCK_MONOTONIC_RAW (`clock_gettime_nsec_np`, counts the sleep; Stopwatch = CLOCK_UPTIME_RAW does not) = the Mac slept: the IOHID client is renewed, the battery read at once, every counter area and IOReport take a new baseline (no rate over a sleep). The SMC keys are enumerated and checked once per source.
- `Poll` returns false (discover again) when a disk, an interface, a GPU, a CPU or an IOHID sensor came or went, or the network names / primary interface changed. Only keys of the catalog are filled.
- Hardware (keys): `mac/cpu` (the chip: "Apple M3 Pro" / Intel brand string) with the clusters `mac/cpu/P`, `mac/cpu/E`, `mac/cpu/M` ("P-Cluster" …, `ParentKey` = `mac/cpu`, Apple Silicon only), `gpu/<n>` ("Apple M3 Pro GPU (18 Kerne)", "AMD Radeon Pro 5500M"), `mac/memory` ("Arbeitsspeicher"), `disk/<bsd>` (the model; the first internal disk also holds the SMC/IOHID drive temperatures), `net/<interface>` ("WLAN (en0)"), `mac/battery` ("Akku"), `mac/fans` ("Lüfter"), `mac/power` ("Stromversorgung": power, voltage and current rails), `mac/board` ("Mainboard": board, air and Wi-Fi temperatures). Placeholders when sensors name hardware nobody found: `gpu/0` ("<Chip> GPU" / "Grafik"), `disk/internal` ("Interne SSD"). Hardware without sensors is left out. Order: processor + clusters, GPU, memory, drives, network, battery, fans, power, board; within one hardware by kind (level, temperature, load, clock, power, voltage, current, fan, control, throughput, data, energy, factor, time).
- Sensor keys (stable per Mac):
  - `mach/cpu/load/total` ("CPU gesamt"), `mach/cpu/load/<P|E|M>` ("P-Kerne"), `mach/cpu/load/<n>` ("P-Kern 1", "E-Kern 2"; Intel "Kern n" / "Thread n"); `mach/memory/{load, pressure}` (%), `mach/memory/{used, available, app, wired, compressed, cached, swap}` (GB, Activity Monitor's formula: used = app + wired + compressed).
  - `smc/<KEY>` – every plausible T/P/V/I key (°C, W, V, A) named by the table of the chip generation ("P-Kern 3", "System gesamt", "SSD (NAND)"; unknown keys "SMC Tx9z"); `smc/F<n>Ac`, `smc/F<n>Tg` (fan actual and target, RPM; 0 RPM at rest is a value); computed on Apple Silicon: `smc/cpu-max` ("CPU (heißester Kern)"), `smc/cpu-average`, `smc/gpu-max`.
  - `hid/<Product>` (°C, "hid/PMU tdie1", "hid/pACC MTR Temp Sensor2"; a repeated name gets " #2"); `hid/cpu-max`, `hid/gpu-max` only when the SMC has no core sensors.
  - `ioreport/{cpu-power, gpu-power, ane-power, dram-power}` (W), `ioreport/clock/<P|E|M>` (MHz, cluster mean), `ioreport/gpu-clock` (MHz).
  - `gpu/<n>/{load, renderer, tiler, memory-load}` (%), `gpu/<n>/memory` (GB), AMD: `gpu/<n>/{temperature, fan (%), clock, memory-clock, power}`.
  - `disk/<bsd>/{activity (%), read, write (B/s)}`; `net/<interface>/{download, upload (B/s), received, sent (GB since it came up)}`.
  - `battery/{charge, wear (%), temperature, power ("Entladeleistung", W ≥ 0), charging-power ("Ladeleistung", W ≥ 0), voltage, current (A, negative while discharging), remaining (mWh), cycles (×), time (s, only on battery)}`.
- Roles (the first candidate present wins; `MacSensorRoles`): CpuTemperature `smc/cpu-max` → `hid/cpu-max` (Intel: TCXC, TCXc, TC0D, TC0E, TC0F, TCAD, TC0P, TC0H); CpuLoad `mach/cpu/load/total`; CpuPower `ioreport/cpu-power` (Intel: PCPC, PCPT, PCTR, PC0C); CpuClock `ioreport/clock/P` → M → E; GpuTemperature `smc/gpu-max` → `hid/gpu-max` → `gpu/*/temperature` (Intel: TG0D, TG0P, TGDD, TCGC); GpuLoad `gpu/*/load`; GpuPower `ioreport/gpu-power` → `gpu/*/power` (Intel: PG0R, PCPG, PCGC); GpuMemoryLoad `gpu/*/memory-load`; MemoryLoad / MemoryUsed `mach/memory/load` / `used`; DriveTemperature `smc/TH0x` → `hid/NAND CH0 temp` → `hid/NAND*` → TH0a, TH0b, TH0P; DriveActivity the internal disk → `disk/*/activity`; NetworkDownload / Upload the primary interface (the first network service by the network settings' order that is up and has an address; without the services the busiest interface) → `net/*`; BatteryCharge `battery/charge`; BatteryPower `battery/power` → `smc/PPBR`; FanSpeed `smc/F0Ac`; SystemPower PSTR (a Mac without battery whose PSTR reads 0: PDTR, then PD0R); MotherboardTemperature (Intel) `smc/Tm0P`.
- Status (`SourceName` "macOS"): Unavailable "Keine Sensoren gefunden" without sensors; Limited "Virtuelle Maschine: keine Temperaturen, Lüfter und Leistungswerte" in a VM; Limited "ThixSense läuft unter Rosetta: manche Sensoren fehlen", hint "Die Apple-Silicon-Version installieren" under Rosetta; Limited "Kein Zugriff auf den SMC: …" without the SMC; else Full "<n> Sensoren" – with the hint "macOS 27 gibt die CPU-Leistung nicht mehr frei; …" when the CPU power counter stays frozen under load for 5 ticks.
- macOS 27 guards (`MacSensorMath.FilterPower`): a CPU/ANE/DRAM power of 0 W while the CPU load is above 10 % (macOS ≥ 27) and any power above 10 × system power + 100 W are left out.

### MacSystemInfo
- `static MacSystemInfo.Read()` – the summary of this Mac (SystemInfoService calls it once on macOS and keeps it): sysctl + IORegistry (`MacSystemFactsReader`: chip – under Rosetta the real one –, cores, P/E cores from `hw.perflevelN`, memory, caches, CPU features, macOS version/build, uptime from `kern.boottime`, the top P-cluster clock from the DVFS table, the battery capacities) plus `system_profiler -json SPHardwareDataType SPDisplaysDataType SPMemoryDataType SPNVMeDataType SPSerialATADataType SPPowerDataType SPNetworkDataType` through `ProcessRunner` (45 s timeout; failed or too slow = the sysctl part only).
- Mapping: Os ("macOS Sequoia" / "macOS Tahoe" / "macOS" for an unknown major version, version, build, "arm64" / "x64", uptime); Computer (AppInfo.MachineName, "MacBook Pro (Mac15,6)", "Apple"); Cpu (name, vendor Apple/Intel, cores, threads, P/E cores, packages, base clock (Intel), max clock, L1/L2/L3, features NEON/AES/SHA/SHA3/BF16/SME or SSE4.2/AVX/AVX2/AVX-512/AES/SHA); Gpus ("Apple M3 Pro (18 Kerne)", vendor, dedicated VRAM); Memory (total from sysctl, type, the populated slots of Intel Macs with JEDEC maker names and decoded part numbers); Motherboard ("Apple", model identifier, firmware = boot ROM version); Drives (NVMe and SATA with size, interface, kind Nvme/Ssd/Hdd); Displays (built-in by panel type "Liquid Retina XDR", physical pixels, refresh rate); NetworkAdapters (network services "WLAN (en0)" by the order of the network settings, kind, Ethernet link speed); Battery (design and full charge capacity = mAh × present voltage, so the health is exact; cycles; "Li-ion"). Never in it: serial numbers, UUIDs, MAC or IP addresses, volume names.

### Internal parts the tests use *(tests)*
`SmcValue` (FourCC, TryDecode, TryDecodeText), `SmcKeyCatalog` (Describe, GroupOf, IsPlausible, IsKeptAtDiscovery, FanKeys), `MacPlatform.ParseChip`, `HidSensorNames`, `MacSensorMath` (CpuLoad, EnergyToWatts, FilterPower, AverageFrequency, ParseDvfsTable, ParseAccClusters, Rate, Memory, ClassifyWindow, IsAfterSleep), `CounterWindow<T>` (Advance, Set, RepeatLast), `SocFrequencyTables.FromProperties`, `SocMetricsReader.Interpret`, `NetworkCounters.Parse` / `IsShown`, `NetworkNames`, `BatteryState.From`, `GpuSample.From` / `DisplayName` / `IsModelIdentifier`, `MacCatalogBuilder`, `MacSensorRoles`, `MacSourceStatus.Build`, `SystemProfilerParser`, `SystemProfiler` (ReadProfile, ReadNetworkServices, LastNetworkServices), `MacSummaryBuilder`.

## Business (`ThixSense.Core.Business`)

### SensorHub
- `MinIntervalMs` / `MaxIntervalMs` – 250 / 10 000.
- `event Updated(SensorSnapshot)` – after every tick, on the polling thread.
- `Current` – the last snapshot (`SensorSnapshot.Empty` before the first tick).
- `Source` – the source read now (null = stopped). `IsRunning` – the polling thread runs.
- `Interval` – the polling interval from the settings (clamped). `HistoryWindow` – how far `History` reaches (setting HistoryMinutes).
- `Start(source = null)` – stops a running hub, takes the source (null = `SensorSources.Create(false)`), starts the polling thread; stats and history start anew.
- `Stop()` – ends the thread, then disposes the source, Current = Empty. A source call that does not return within 3 s: the source is left to its thread (logged, never disposed under a running call) and Stop returns anyway.
- `ResetStatistics()` – min/max/avg/count start anew from the current values (history stays; a sensor without a value now has no stats until its next value); raises `Updated`.
- `History(key)` – `(Time, Value)` of the last `HistoryWindow`, oldest first (empty for an unknown key); about `MaxHistoryPoints` (2400, *tests*) at most: a window with more ticks (short interval, long window) is thinned, the newest point is always the latest value.
- `UseSourceForTests(source)` – takes the source without a thread. `PollOnceForTests()` *(tests, snapshots)* – one tick now on this thread, returns its snapshot. `RetryDelay(failures)` *(tests)*.
- Behaviour: the source is called outside the hub's lock (History, ResetStatistics, Current and Stop never wait for it); a sensor the source leaves out of a tick has no current value in that tick; the snapshot's status is read after the tick's calls. A throwing source → logged, Status Unavailable "Die Sensorquelle antwortet nicht: …" (hint "ThixSense versucht es in Kürze erneut."), no current values, discovered and polled again – at the next tick, after a second failure in a row 5 s later, from the fifth every 30 s; Poll = false → Discover + one more Poll; sensors gone lose their stats and history. After every tick `AlertService.Evaluate`.

### SensorFormat
- `German` – the de-DE culture (fixed: the CSV of a log with a decimal comma). `Culture` – the culture of the values a person reads (the program's choice at the start; de-DE gives the examples below).
- `KindName`, `HardwareKindName`, `RoleName`, `Unit`, `Duration` – in the language of the program ("U/min" / "RPM", "Std." / "h").
- `Value(SensorInfo, value)` / `Value(kind, value)` – "54 °C" ("129 °F" with the setting), "4.812 MHz", "65,3 W", "1,250 V", "1.250 U/min", "12,4 MB/s", "45 %" ("4,5 %" below 10), "15,9 GB" ("2,00 TB" from 1024 GB), "9.600 MB" ("10,0 GB" from 10 240 MB), "1,50 A", factors "1,02 ×" (a whole factor from 100 on is a count: "145.192", "212" – no "×"), "2 Std. 5 Min." ("12.648 Std." from 100 hours); "–" for NaN.
- `Value(kind, value, unit)` – the same with an explicit TemperatureUnit.
- `ValueScaled(kind, value, reference)` – the value in the unit `reference` is shown in, so that current, minimum, maximum and average of a row share one unit ("0,4 MB/s" beside "120,3 MB/s"; GB/TB, MB/GB); other kinds as `Value`.
- `Number(kind, value, unit)` – only the number ("54", "65,3"), for columns whose header has the unit.
- `Unit(kind)` / `Unit(kind, unit)` – the shown unit: "°C"/"°F", "U/min" for fans, else the base unit (throughput "B/s").
- `ToBase(kind, shown)` / `ToBase(kind, shown, unit)` – a typed value (°F) into the base unit (°C); other kinds unchanged.
- `FromBase(kind, value)` / `FromBase(kind, value, unit)` – base value into the shown unit.
- `Rate(bytesPerSecond)` – "512 B/s", "1,5 KB/s", "12,4 MB/s", "2,4 GB/s" (1 KB = 1024 B).
- `Duration(seconds)` – "45 s", "12 Min.", "2 Std. 5 Min.", from 100 hours only the hours "12.648 Std." (operating hours of a drive); "–" for NaN.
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
- `Create(AlertInput)` / `Update(id, AlertInput)` – validated (fields Name, SensorKey, Threshold, DurationSeconds, CooldownMinutes); a rule by role (SensorKey empty) takes `Kind = KindOf(Role)`; a rule by key without ComputerId is for this computer (keys are only stable per computer); synced.
- `Delete(id)` – tombstone until the cloud has it.
- `ToInput(rule)` – the form's values of a rule.
- `AppliesHere(rule)` – ComputerId null or this computer.
- `SensorOf(rule, catalog)` – the watched sensor here: by key, else (key empty) by role; null when this computer has none.
- `RulesFor(sensor, catalog)` – the rules of this computer that watch the sensor (by key or by role), by name (the sensor's tab "Warnungen").
- `Describe(rule)` – "CPU-Temperatur über 90 °C für 10 s".
- `Evaluate(snapshot)` – called by the hub after each tick: fires after DurationSeconds beyond the threshold, rearms after DurationSeconds back, not again before CooldownMinutes; a rule whose sensor is gone or gives no value in the tick starts over (not fired, nothing counting; the cooldown stays). On firing: first `Fired`, then – StartLog, no log running – the log; a log that cannot start (or a listener that throws) is logged and keeps back neither this notification nor the other rules'.
- `ResetForTests()` *(tests)*.

### LogService
- `record LogOptions { Name, Note, SensorKeys (empty = every sensor not hidden), IntervalMs?, DecimalComma? }` – null = the settings.
- `record LogSeries(Sensor, Values)` – values of one sensor (NaN = no value). `record LogSamples(Times, Series)` – `LogSamples.Empty`.
- `MaxNameLength` (100), `MaxNoteLength` (2000), `MaxSyncedSampleBytes` (1 300 000: packed samples up to this size may go with the log – the whole record must also fit `SyncContract.MaxDataLength`), `MaxReadSamples` (10 000).
- `event RunningChanged(LogSession?)` – a log started (the session) or stopped (null).
- `IsRunning` – a log runs. `Current` – the running log with its sample count so far, or null.
- `List(search = null, computerId = null)` – logs newest first; search in name, note, computer; FileName filled for this computer's files.
- `Get(id)` – one log (with FileName) or null.
- `Start(options = null)` – policy DisableLogging, fields Name and Note (lengths), one at a time, sensors of `SensorHub.Current.Catalog` (none → error); writes `ThixSense_<computer>_<date_time>.csv` into `SettingsService.SensorLogFolder()` (a folder that cannot be made or written → field LogFolder); a sample per hub tick when the interval has passed (an empty cell for a sensor without a value in that tick); ends itself at the size limit and when the file cannot be written any more.
- `Stop()` – ends the running log: End, SampleCount, per-sensor min/max/avg, Samples (packed when small enough, see LogSession); returns it or null. Never throws: a file that cannot be closed or a record that cannot be saved is logged (StartWithApp finishes the record), `RunningChanged(null)` always comes. Closes and packs outside its lock (at most a 32 MB CSV is packed, streaming, stopping as soon as it is too large) – still file work: call it off the UI thread where possible.
- `Update(id, name, note)` – fields Name, Note.
- `Delete(id)` – a running log must be stopped first; deletes its CSV here; tombstone.
- `ReadSamples(session)` – from the CSV here, else from `Samples`, line by line; at most `MaxReadSamples` samples (a longer log is thinned evenly: every 2nd, 4th … sample from the first); `LogSamples.Empty` when neither is there or they cannot be read. File work: call it off the UI thread for a large log.
- `HasSamples(session)` – whether ReadSamples finds something on this computer.
- `EnsureFolder()` – the log folder (`SettingsService.SensorLogFolder()`), made when missing ("Ordner öffnen").
- `Export(session, targetPath)` – copies the CSV as a stream (UTF-8 BOM); field ExportPath (also when the file cannot be written, or is the log's own file); error "liegen nur auf &lt;Computer&gt;" without samples.
- `StartWithApp()` – at app start: open logs of this computer (ended hard: crash, power loss, shutdown) are finished from their CSV – End (the last sample), SampleCount, per-sensor min/max/avg, Samples; StartAtLaunch starts a log with the first snapshot that has sensors. Reads every open log's file: call it off the UI thread.
- CSV: `;` separator, CRLF, decimal comma optional, UTF-8 with BOM, header `Zeit;<Hardware> – <Sensor> [Unit]…;Zeit (UTC)`, first column the local time `yyyy-MM-dd HH:mm:ss.fff`, last column the same moment in UTC (same format; read back by it), values base unit with up to 3 decimals. Logs of older versions (only `Zeit`, without milliseconds) are read with this computer's offset at the log's start.
- `ForgetFile(id)`, `BuildCsv(sensors, samples, decimalComma)`, `Pack(csv)`, `WithSamples(session, samples)` (the samples only when the whole record fits one cloud item) *(internal: sync, sample data)*; `CreateFileForTests` *(tests)*.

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
- `Set(key, preference)` – fields CustomName, ShowInTray (max 4, counted among the sensors of `SensorHub.Current.Catalog` – the tray flags of hardware that is gone never block; no catalog yet: all); a new favourite goes last; a default preference is removed.
- `SetFavorite(key, isFavorite)` – shortcut of Set. `MoveFavorite(key, newIndex)` – reorders the favourites; the index counts the favourites present in the catalog, as `Favorites(catalog)` lists them (those of hardware that is gone keep their place among them).
- `SetCompact(CompactOptions)` – field Columns (1–3).
- `ResetForTests()` *(tests)*.

### SystemInfoService
- `RanksText(ranks)` – "1 (Single Rank)", "2 (Dual Rank)" … of a memory module.
- `Get()` – the SystemSummary (cached; a fixed one when set); the first call reads and blocks for as long as the reader takes (never on the UI thread before the summary is there). Windows: `WindowsSystemInfo.Read()` – without administrator rights and without WMI (registry, GetLogicalProcessorInformationEx, SMBIOS through LHM, SetupAPI + the drivers' keys for graphics memory, drive IOCTLs, QueryDisplayConfig, GetIfTable2, the battery IOCTL; each part on its own, nothing identifying). macOS: `MacSystemInfo.Read()` (seconds: system_profiler).
- `TryGet()` – never waits (the UI thread): the summary when it is there, else null – and the read starts in the background (`Changed` follows).
- `GetAsync()` – the summary, read in the background when not there yet (the app's start reads it this way, before the window).
- `event Changed(SystemSummary)` – the summary was read (first time or again) or set (`UseSummary`); on the reading thread.
- Every summary handed out carries the uptime of now: the read stores `Os.BootTime` (now − the uptime the reader saw), `Get`/`TryGet` compute `Os.Uptime` from it.
- `Refresh()` – reads again; until the new summary is there, `Get`/`TryGet` return the one before (they never wait for it).
- `Report(summary)` – plain-text report in the language of the program ("Bericht kopieren / speichern").
- `UseSummary(summary?)` – a fixed summary (demo, tests, snapshots); null = read the system (a read that began before is not kept).
- `ReaderForTests` *(tests)* – a reader instead of the platform's.

### SensorServiceManager (Windows)
- `enum SensorServiceState` – NotSupported, NotInstalled, Stopped, Running, Outdated (an older protocol: not used, "bitte aktualisieren"), Newer (a newer protocol – another account's ThixSense updated it: not used, "bitte ThixSense aktualisieren").
- `record SensorServiceStatus(Service, IsDriverInstalled, Version?, Message)` – Version: the service's (from its answer, else its program file); init properties `DriverVersion` (PawnIO "2.2.0" or null), `IsDriverLoaded` (the service has PawnIO open: all sensors), `IsDriverRemovable` (ThixSense installed PawnIO – only then offer to remove it), `IsUpdateAvailable` (the installed service is an older version than this program – by the build number; a local build: another version – offer "Sensordienst aktualisieren", not urgent; a newer service never). What the settings offer: `IsInstalled` (Running, Stopped, Outdated or Newer), `CanInstall` (NotInstalled), `CanUpdate` (Outdated, Stopped – the job starts it again – or IsUpdateAvailable while it runs; never Newer), `CanRemove` (IsInstalled), `CanInstallDriver` (installed, PawnIO missing: "PawnIO einrichten"), `CanRemoveDriver` (no service and IsDriverRemovable).
- `ServiceName` / `PipeName` ("ThixSense.Sensors"), `ProtocolVersion` (1), `ServiceArgument` ("--sensor-service"), `DisplayName` ("ThixSense Sensordienst"), `Description`, `IsSupported` (Windows; a platform guard), `ServiceFolder` (%ProgramFiles%\ThixSense\Sensordienst), `ServiceExecutable` (ServiceFolder\ThixSense.exe).
- `GetStatus()` – never throws, needs no rights: the service control manager's state, the running service's answer (up to 0.3 s – call it off the UI thread), PawnIO's uninstall entry and ThixSense's marker. Messages: "Der Sensordienst ist nicht eingerichtet. …", "… eingerichtet, läuft aber nicht.", "… startet …", "… läuft (Version x) und liest alle Sensoren.", "… PawnIO fehlt …", "… kann die Sensoren aber nicht lesen (…) – er versucht es jede Minute erneut.", "… ist veraltet und wird nicht genutzt – bitte aktualisieren.", "… ist neuer als dieses ThixSense und wird nicht genutzt – bitte ThixSense aktualisieren …", "… läuft, antwortet aber (noch) nicht."; NotSupported on macOS.
- `InstallAsync(exe)` (service + PawnIO when missing, one UAC prompt), `UpdateAsync(exe)` (stop, copy, start; installs when missing; a newer service is only started), `RemoveAsync(exe)` (stop, delete, the folder and an empty %ProgramFiles%\ThixSense; PawnIO stays), `InstallDriverAsync(exe)` (PawnIO alone, then the service restarts), `RemoveDriverAsync(exe)` (only a PawnIO ThixSense installed) – the installing ones check the policy DisableSensorService (removing stays allowed); through `ElevationService.RunAsync`; return the `ElevatedResult` (complete message in the language of the program – also the PawnIO part, a needed restart, a newer service kept – and `NeedsAttention`; the settings show it as it is; a declined UAC prompt is a BusinessException "Abgebrochen – …"); afterwards `WindowsSensors.CheckServiceSoon()`.
- `UninstallAsync(exe)` – the part of ThixSense's uninstall that needs rights (`InstallService.Uninstall` calls it while the program file exists): when the service is installed or ThixSense's PawnIO is left, one job (one UAC prompt; none when elevated) removes the service, its folders, the PawnIO ThixSense installed and ThixSense's key in HKLM; null when there is nothing; never throws (declined or failed: `Success` false and the reason).
- The elevated side *(internal, `RunElevated(job)`)*: before anything is downloaded, copied or started (Install, Update, InstallPawnIo) it creates ServiceFolder and checks that it, %ProgramFiles%\ThixSense and %ProgramFiles% (`GuardedFolders`) are writable by administrators only (else refused); never replaces a service whose program is a newer ThixSense than its own (it only starts it, `NeedsAttention`); copies ITS OWN program file (never a path from the job) into ServiceFolder, `sc.exe create ThixSense.Sensors binPath= "\"…\ThixSense.exe\" --sensor-service" start= delayed-auto obj= LocalSystem DisplayName= "ThixSense Sensordienst"` (1073 → `sc config` with the same options), `description`, `failure reset= 86400 actions= restart/5000/restart/30000/restart/120000`, `failureflag 1`, `sidtype unrestricted`, the service's Environment `DOTNET_BUNDLE_EXTRACT_BASE_DIR=<ServiceFolder>\.net`, `start`. PawnIO: the pinned 2.2.0 `PawnIO_setup.exe` downloaded from the official GitHub release into ServiceFolder, size 3 410 960 and SHA-256 `1f519a22…3032` checked on the open file, `-install -silent` (0 / 3010 = restart needed), marker HKLM\SOFTWARE\ThixSense\SensorService InstalledPawnIo = 1; an older PawnIO (&lt; 2.0) is reported ("veraltet"), never upgraded; another program's ≥ 2.0 is left alone; removal runs PawnIO's own uninstaller with `-uninstall -silent`. Uninstall (`UninstallSensorService`): stop and delete the service, its folder, %ProgramFiles%\ThixSense when empty, ThixSense's PawnIO (the service is not started around it), then HKLM\SOFTWARE\ThixSense (a PawnIO that did not go keeps the marker). sc.exe (60 s) and the setups (5 min) run through ProcessRunner; one past its time ends the job with a result that says so.
- `FactsForTests`, `MachineForTests`, `PawnIoReleaseForTests`, `Describe(facts)`, `CreateArguments(exe)`, `ConfigArguments(exe)`, `SettingArguments()`, `ServiceEnvironment()`, `ScProgram`, `UninstallerOf(text)`, `GuardedFolders`, `BuildNumberOf(version)`, `CompareVersions(service, app)` *(tests)*.

### ElevationService
- `enum ElevatedJobKind` – InstallSensorService, UpdateSensorService, RemoveSensorService, InstallPawnIo, RemovePawnIo, UninstallSensorService (the uninstall of ThixSense: service, folders, ThixSense's PawnIO, its HKLM key).
- `record ElevatedJob(Kind)` – only WHAT to do (no path); `Format` (`CurrentFormat` 1), `Id` (a new GUID: every job file and its hash differ), `Language` ("de" / "en" of the program that asked: the elevated process answers in it). `record ElevatedResult(Success, Message)` – init `NeedsAttention` (it worked, but the message says something to do or know: a restart, PawnIO missing, a newer service kept).
- `HostArgument` ("--elevated"), `DeclinedCode` (1223). `IsElevated` – this process has administrator rights.
- `RunAsync(job, exe, ct)` – policy DisableSensorService for the jobs that install (`Installs(kind)`: InstallSensorService, UpdateSensorService, InstallPawnIo; removing is always allowed); the job's JSON as `elevated-<id>.json` in ThixSense's temp folder (`AppPaths.TempDirectory` = &lt;data&gt;/temp), `exe --elevated <job.json> <sha256 of the JSON>` with UAC (runas, hidden) / osascript; waits; reads `<job>.result.json`; deletes both. A declined prompt (1223) → BusinessException "Abgebrochen – ohne Administratorrechte kann der Sensordienst nicht eingerichtet werden." (a removal: "… lassen sich der Sensordienst und PawnIO nicht entfernen.").
- `RunHost(jobFile, sha256)` – the elevated side ("--elevated", wired in Program before Avalonia): the job file must be a full path to a .json without "..", its SHA-256 the one of the command line ("Der Auftrag wurde nach der Abfrage verändert – nichts ausgeführt."), format and kind known, policy allowed, the process really elevated; then `SensorServiceManager.RunElevated`; writes `<job>.result.json` – also after an exception nobody expected ("Der Auftrag ist fehlgeschlagen: …"); exit 0 success, 1 failed or refused, 2 no result written. Windows 11's redirection guard on (no user junctions followed).
- `ForTests` (the whole job), `LauncherForTests` (the elevated start: exit code or Win32Exception 1223), `IsElevatedForTests`, `ReadJob(json, sha256)`, `HashOf(json)`, `IsJobFilePath(path)`, `Installs(kind)` *(tests)*.

### SettingsService
- Limits: `MinPollingIntervalMs`/`MaxPollingIntervalMs` (250/10 000), `MinHistoryMinutes`/`MaxHistoryMinutes` (1/120), `MinLogIntervalMs`/`MaxLogIntervalMs` (250/60 000), `MinLogFileMegabytes`/`MaxLogFileMegabytes` (10/4 000), `MinCompactOpacity` (0.6), `ShareStatusChoices` (0, 1, 5, 15).
- `event Changed(AppSettings)` – after every save.
- `Get()` – the settings.
- `Update(change)` – policy LockConfiguration; validated (fields PollingIntervalMs, HistoryMinutes, CompactOpacity, ShareStatusMinutes, LogFolder, LogIntervalMs, LogMaxFileMegabytes); keeps Cloud, LogFiles and the compact position.
- `Remember(change)` – window place, size and mode (a mode other than Normal, Maximized or FullScreen is Normal) and folded menu (no lock).
- `RememberCompactPosition(x, y)` – the compact view's position (no lock).
- `RememberSensorTable(change)` – the folded groups and the density of the sensor table (no lock).
- `SensorLogFolder()` – the log folder (setting or data folder/sensor-logs).
- `UpdateCloud(change)`, `UpdateLogFiles(change)` *(internal: sync, logs, snapshots)* – the cloud connection and the CSV paths of the logs (no lock).

### ReportService
- `SaveSystemReport(summary, targetPath)` – writes `SystemInfoService.Report(summary)` as UTF-8 text with BOM ("Bericht speichern …"); field ReportPath (no full path, or the file cannot be written).
- `EnsureDiagnosticFolder()` – the folder of the program's diagnostic log (`AppPaths.LogDirectory`), made when missing ("Log-Ordner öffnen": settings, tray, problem report); BusinessException when it cannot be made.

### AccessPolicy (HKLM\SOFTWARE\Policies\ThixSense, macOS profile info.schmoldt.thixsense)
- `IsConfigurationLocked`, `IsCloudDisabled`, `AreUpdatesDisabled`, `IsLoggingDisabled`, `IsSensorServiceDisabled`, `IsStatusSharingDisabled` – the policies.
- `Names` – their names; `IsAnySet` – one of them is set. `MacPolicyDomain` ("info.schmoldt.thixsense"; read from `/Library/Managed Preferences`, value true or 1). `UsePolicyReaderForTests(reader)` *(tests)*.
- `EnsureConfigurationEditable()`, `EnsureCloudAllowed()`, `EnsureUpdatesAllowed()`, `EnsureLoggingAllowed()`, `EnsureSensorServiceAllowed()` – throw the BusinessException of the policy.

### SyncService (unchanged from the scaffolding; app `sense`)
- `enum CloudState`, `record SyncStatus(State, Message, LastSync?)` – `IsConnected`.
- `event StatusChanged`, `Status`, `IsConnected`.
- `ConnectInBrowserAsync(serverUrl, deviceName, onCode, openAddress, ct)`, `ConnectAsync(serverUrl, userName, password, deviceName, ct)`, `ConnectFromLauncherAsync(ct)`, `DisconnectAsync()`.
- `Start()`, `Stop()`, `Kick()` (sync now), `NormalizeServerUrl(url)`.
- Behaviour: a sign-in marks for upload only what this computer may write – every alert, and of computers, preferences and logs only this computer's own (`SenseStore.MarkAllPending(thisComputerId)`); a push the cloud refuses because it has a newer version is settled here (never sent again), also when the newer version is a delete of a row deleted here too; a log too large for one item goes without its samples instead of staying local.

### DataEvents
- `record DataChange(Kind, Id?, IsRemote)`; `event Changed(DataChange)` – every change of alerts, logs, computers, preferences (here or from the cloud).

### SampleData
- `DesktopId`, `MacBookId` – the ids of the demo computers. `Create()` – favourites, tray sensors, three alerts, two logs with samples and the MacBook's ComputerEntry (once per data folder; for snapshots, self test, tests).

### UpdateService (OTA updates; scaffolding + the guards of ThixSense)
- `CanUpdate` – this build looks for updates (release/nightly, not DisableUpdates, Windows or a Mac app bundle). `InstallBlocker` – why this copy cannot replace itself (macOS: `MacAppBundle.ReplaceBlocker`), with what to do, or null (Windows: always null).
- `CheckAsync()` → `UpdateCheckResult(IsUpdateAvailable, Message, Manifest?, IsBlocked)`: a newer version that this copy cannot install is `IsBlocked` (not available, `Message` = "Version … ist verfügbar. " + the blocker); it also forgets the install markers of versions this build has reached.
- `DownloadAndStartInstallerAsync(manifest, progress, ct, showWindowAfter)` – refuses with the blocker before downloading (BusinessException); after the SHA-256 check it writes the marker `updates/install-started-<build>` and hands over (Windows "--update", macOS the replacement script); a failed hand-over removes the marker.
- `DecideAutoInstall(manifest, isWindowInUse)` → `AutoInstallDecision` Install | WaitWhileLogging (`LogService.IsRunning`: a full auto update never cuts a log) | WaitWhileWindowInUse | SkipFailedVersion (`HasInstallFailed(manifest)`: the marker of that build exists and an older build runs – the installation failed and the old version came back; only an install by hand tries it again).
- Unchanged: `ManifestFileName`, `WindowsUpdateArgument`, `CheckInterval`, `LastCheck`, `LastResult`, `PlatformKey`, `ReleaseTag`, `ManifestUrl`, `ReleasePageUrl`, `IsNewer`, `PackageFor`, `ShowWindowAfterUpdate`, `TakeShowWindowAfterUpdate`.
- The app's `UpdateCoordinator` checks 45 s after the start and every 6 h; a full auto update follows `DecideAutoInstall` (waiting: one more look every 10 minutes, only one pending); a blocked or failed version is told once per version and run (notification → Einstellungen › Updates). `InstallAsync` no longer stops the log first: `ExitApplication(forUpdate: true)` ends it cleanly once the installer has started.

### MacAppBundle
- `Current` (the bundle of this process or null), `ReplaceBlocker(bundle)` – null when the update script can swap the bundle; else the reason: App Translocation (path contains `/AppTranslocation/`), the disk image or a read-only drive (`/Volumes/…` without write access), a folder this account may not write (a standard user and an administrator's /Applications). Each says "ThixSense in den Programme-Ordner ziehen …" (or: an administrator installs it). The probe creates and deletes a file next to the bundle.

### Unchanged scaffolding
AutostartService, InstallService, InstallerOptions (setup, autostart; also `MinimizeToTrayOption` "--minimize-to-tray" =
`InstallerConfig.MinimizeToTray` / `InstallChoices.MinimizeToTray`, applied to `AppSettings.MinimizeToTray`) and the infrastructure
(SenseStore, SettingsStore, TokenStore, CloudClient, AppPaths, AppInfo, AppClock, Log, ProblemReports, ProcessRunner) keep their
interfaces; `AppPaths.DatabaseFile` is `sense.db`, `AppPaths.DefaultSensorLogDirectory` is `<data>/sensor-logs`, `AppPaths.LogDirectory` is the
diagnostic log of the program (daily files `thixsense-<date>.log`; those older than 14 days are deleted when a day's first line is written),
`AppPaths.TempDirectory` is `<data>/temp` (the elevated jobs).
`InstallService.Uninstall(deleteUserData, log)` (Windows) first removes the sensor service, its folder, ThixSense's PawnIO and its HKLM key through
`SensorServiceManager.UninstallAsync` (one UAC prompt while the program file still exists; declined or failed: a logged step, the uninstall goes on).
