# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.
The binding design is `docs/DESIGN.md`; the public surface of the business layer is `docs/API.md` (keep it exact when a member changes).

## What ThixSense is

**A hardware monitor for Windows, macOS and Linux** – an alternative to HWiNFO (desktop app with a window and a tray / menu bar icon): every sensor of the
computer (temperatures, clocks, loads, power, voltages, currents, fans, drives, network, battery) with **Aktuell / Minimum / Maximum /
Durchschnitt** and a short history, a **system summary**, a **compact view** (small window always in front), **values in the tray / menu bar**,
**logs** (CSV, statistics, charts), **alerts** (rules that notify) and **devices** (every computer of the account through MatCloud). UI in
**German and English** (MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language (Einstellungen › Allgemein) overrides it
at the next start; code, comments and identifiers English.

**MatCloud** (the cloud of all Thix apps, sibling repository `../MatCloud`, app id **`sense`** since contract 1.18.0, the **general
sync**, no module of its own) carries the alerts, the logs (with their samples when small), the status of every computer and the sensor
preferences of each computer – never a path.
The sign-in at MatCloud starts with `https://matcloud.info` (`SyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), SQLite (Microsoft.Data.Sqlite), **LibreHardwareMonitorLib 0.9.6** (MPL-2.0, Windows build only) and the
**PawnIO** driver (GPL-2.0, downloaded on demand by the elevated job, never shipped). The app follows MatDesign's rules DESK, TRAY and SETUP.
Accent `#E11D48`.

**Where the values come from** (`SensorSources.Create`): on **Windows** `WindowsSensors.Create()` = `WindowsSensorSource` – LibreHardwareMonitor
in the app's process without rights (loads, GPU, memory, real network adapters, battery, controllers; CPU power and clocks from Windows' own
counters and the drives from IOCTLs, under LHM's keys) and, when it answers, the **sensor service** on top (the same ThixSense.exe as
`--sensor-service`, LocalSystem, in `%ProgramFiles%\ThixSense\Sensordienst`, with PawnIO: CPU temperatures, voltages, mainboard fans, SMART) over
the read-only pipe `ThixSense.Sensors`. On **macOS** `MacSensors.Create()` = `MacSensorSource` – Mach, SMC, IOHID, IOReport, IOAccelerator,
IOBlockStorageDriver, IFMIB, AppleSmartBattery, no rights. `--demo` = `DemoSensorSource`. The **system summary**: `WindowsSystemInfo` (no WMI,
no rights) / `MacSystemInfo` (sysctl, IORegistry, `system_profiler -json`), read off the UI thread by `SystemInfoService`. Keys, names, roles and
statuses of both platforms are in `docs/API.md`.

## Build / run / test

- `dotnet build ThixSense.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`); `Sensors/Windows/Lhm/` (LibreHardwareMonitor, the service host) is compiled
  only in the Windows build.
- `dotnet run --project src/ThixSense -- --demo` (or `THIXSENSE_DEMO=1`): the app with the demo desktop "ANNA-PC" as its sensor source and its
  summary; without `--demo` the real sensors of this computer (Windows without the sensor service: state Limited).
- **The command line** of the one program (`Program.Main` first, then `App`):
  - `--sensor-service [--console]` (Windows): the service host under the service control manager (data folder = the admin-only service folder);
    `--console` runs the same host as a normal process until Enter / Ctrl+C (development). Exit 2 in a build without LHM.
  - `--elevated <job.json> <sha256>`: the elevated job (`ElevationService.RunHost` → `SensorServiceManager.RunElevated`); exit 0/1/2.
  - `--sensors-report [<file>] [--service-pid <id>] [--demo]` (no window): the platform source's status, catalog with roles and values after two
    polls, then the system report as text and JSON; default file `thixsense-sensors.txt` in the current folder; exit 0 sensors found, 1 none,
    2 not writable. `--service-pid` trusts the pipe of that process (the `--console` host).
  - These three run before Avalonia: no window, no settings, no single instance. `--snapshot <folder>` and `--self-test [<report>]` get a
    fresh temporary data folder.
  - The app: `--demo`, `--autostart` (the sign-in entry; hidden when "Im Infobereich starten"), `--tray` (after an update: hidden unless the
    update was asked for in the window) – both shown with "Anwendung ins Tray minimieren" off (no tray to hide in).
  - The setup (`InstallerOptions`, SETUP-05/08): `--quiet [options] [--start]`, `--update [options]`, `--uninstall [--quiet]`,
    `--configure [options]` (both systems: apply only), options `--desktop-shortcut=yes|no`, `--autostart=yes|no`,
    `--automatic-updates=yes|no`, `--minimize-to-tray=yes|no`, `--file-types=none|default` (ThixSense opens no files); an unknown option or
    value → exit 2. On Windows a published single-file exe started outside `%LocalAppData%\Programs\ThixSense` opens the setup assistant.
- `dotnet test tests/ThixSense.Tests` – about 233 tests, about 4 minutes, one after another (no parallel tests). **Never a real sensor**
  (except the one macOS-only test of `MacTests`): the hub reads `DemoSensorSource` or a scripted source of the test, ticked synchronously with
  `SensorHub.PollOnceForTests()` at pinned times (`AppClock.Pin`); inside a test host `WindowsSensors.Create()` gives `NullSensorSource` (on
  macOS `SensorSources.Create(false)` gives the real source). `TestData` gives every test its own data folder, tokens
  in memory, its own handoff folder, no policies, a fixed computer id (`ComputerService.UseComputerIdForTests`), the demo desktop's summary
  (`SystemInfoService.UseSummary`), no programs (`ProcessRunner.ForTests`), no opened files or addresses (`FileSystemActions.ForTests`,
  `Ui.OpenExternalForTests`), no UAC (`ElevationService.ForTests`). The test files:
  - `SensorTests` – the hub against scripted sources (stats, a sensor without a value, a failed tick, reset, history window and thinning,
    discovering again, a throwing / hanging / never returning source, its own thread, no source), the demo computers (every sensor, deterministic,
    the MacBook's clusters and battery), formatting (°F, units, German names), alert evaluation (duration, rearm, cooldown, other computer,
    no value, a log that cannot start).
  - `CoreTests` – store round trip of every entity and the relational columns, alert CRUD + errors at fields, logs (CSV, statistics, samples,
    another computer's log, policy, size limit), status sharing, sensor preferences, settings validation, policies, system report + JSON.
  - `LogTests` – a file that cannot be written any more, a log ended hard, milliseconds and UTC, time zones and older logs, long logs read line
    by line and thinned, samples only when the whole record fits the cloud, name and note at the start.
  - `SyncTests` – two computers against `FakeCloud`: an alert shared and deleted with a tombstone, status and logs of the others, own
    preferences, the items as JSON, a delete on both sides, signing in sends only what this computer writes, a log too large goes without its
    samples, sign-in in the browser, a wrong password at its field.
  - `PlatformTests` – setup install/uninstall (also removing the sensor service, declined prompt), command line + `installer.json`, setup
    assistant, LaunchAgent / autostart, the window after an update, updates (own channel, higher build, local build, policy, waiting while a
    log runs, a failed version, a Mac bundle that cannot be swapped, the Mac update script).
  - `WindowsTests` – LHM types, names (German on screen), roles (CPU, GPU, battery, drives' power-on hours), derived sensors, the service merged
    over the local source, the pipe protocol and a pipe end to end in-process (ACL, trust, idle clients, one account cannot take every
    instance), an outdated / newer / not reading service, a later look that never holds up a poll, the elevated job's checks, sc.exe command
    lines, install / update / remove / uninstall steps, PawnIO download check and removal, folder checks, hanging programs, the service status
    in words and the actions offered, failure throttling, idle hard disks, log file cleanup, the Windows summary mapping (also ARM). Tests that
    need Windows' APIs return early elsewhere.
  - `MacTests` – the pure macOS parts on every system: SMC struct, FourCCs, decoding, key tables per chip generation, plausibility, chip
    parsing, IOHID names and tdev, IOReport energy, clocks and DVFS tables (M1–M5, Ultra), the macOS 27 guards, CPU ticks, memory, counter rates
    (wrap, reset, 100 ms window, sleep), IFMIB, network names, battery (Apple Silicon, Intel, none), GPU statistics, catalog, roles, system power,
    placeholders, natural order, status, the system_profiler fixtures (`Fixtures/mac/macbook-pro-m3-pro.json`, `imac-intel-2019.json`) into the
    summary, nothing identifying in it; one test runs only on macOS: the real source discovers and polls twice without throwing.
  - `UiTests` – every page light/dark and the section keys, title bar (sensors, a running log, hours past a day), "Log-Ordner öffnen", settings
    tabs + °F, the snapshot, word mark, version, tray menu order, `No_window_writes_a_colour_of_its_own`, the two copies (MatDesktop, MatCloud
    contract).
  - `SensorUiTests` – the sensor table (search, filters, star, hide, rename, tray, copy), reset, tight rows and folded groups kept, the sensor
    detail with its chart and tabs, 300 sensors at four ticks a second (rows built once, only those on screen updated), one unit per row, axis
    labels, tabular figures in tiles.
  - `LogAlertUiTests` – an alert through its form (errors at fields, °F, a German thousands dot), "Protokoll starten" hidden by policy, a log
    started / stopped / opened / exported / deleted, the log list read off the UI thread, an unwritable log folder, another computer's log.
  - `SettingsDevicesUiTests` – the settings of the sensors (Windows parts only on Windows), the overview's tiles and source hint, the page
    System with its report, the page Geräte with the computers that came through `FakeCloud`.
  - `CompactTrayUiTests` – the compact view (title bar, Ctrl/Cmd+K, its menu, sizes, columns, its place), the tray menu with favourites, compact
    view and log, the value icons and their short numbers.
  - `NarrowWindowUiTests` – the narrowest window (860 px): sensor names stay readable, the log list drops counts first, the compact button whole.
  - `SystemSummaryUiTests` – pages never wait for the summary; the uptime counts on from the boot time.
  - `ExitUiTests` – the window hides on its own close but lets the system end the app; a shutdown ends the running log with its statistics;
    "Anwendung ins Tray minimieren" off takes the tray icon away and closing ends ThixSense.
  - `LanguageTests` – the program in English: every page, tab and form of the main window (also the sensor service in three states, the cloud
    signed in), the compact view and its menu, the tray menu and the setup show no German word (`GermanWord`); the computers' names and the folders
    on the disk (the logs, `Sensordienst`) are data. The setting row offers the system, Deutsch and English.
  - `GermanTexts` (a module initialiser) pins the tests to German texts and de-DE formats on every runner; `THIXSENSE_TEST_SYSTEM_CULTURE=en-US`
    plays an English CI runner (run the tests once with it before a push).
  - Helpers: `TestData`, `UiHarness` (main window at the pictures' size, settle, screenshots, clicks, typing, ticks, field errors), `FakeCloud`
    (MatCloud's sign-in and general sync in memory), `Repository` (the folder of ThixSense.slnx for tests that read sources).
  `THIXSENSE_SCREENSHOTS=<folder>` keeps the screenshots.
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor`
  of `UiLoop` (`using static ThixSense.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a
  job it ran: in a window at rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before
  is gone, and closes the windows a test left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and
  `--blame-hang-timeout` (`WorkflowTests`): a test that hangs is named and ends the job.
- **What cannot be verified here:** the **installed sensor service under LocalSystem with PawnIO** (the UAC install, the real service and its
  pipe, SuperIO/EC/SMART readings through PawnIO) – the tests script its state (`SensorServiceManager.FactsForTests`), record the job's steps
  (`MachineForTests`, `ProcessRunner.ForTests`) and run the pipe inside the test process; the owner tries it on his computers (for development:
  `ThixSense.exe --sensor-service --console`, then `--sensors-report <file> --service-pid <id>`). **Real macOS runs**: no native macOS call has
  run on real hardware yet – what to check on a Mac is in `docs/MACOS-CHECKS.md`; CI's macOS VM (`macos-15-intel`) runs
  `MacTests.The_macos_source_discovers_and_polls_this_mac_without_throwing`. Real Windows sensors only as far as CI's Windows VM shows them
  (`--sensors-report` of the published program).
- **Snapshots:** `dotnet run --project src/ThixSense -- --snapshot docs/images [--language en]` (German without `--language`; on Windows: the setup pictures are skipped elsewhere) draws
  every window headless (light, dark, 1x, natural size) with the demo desktop as source (ten minutes of ticks before the pictures), `SampleData`
  (favourites, tray sensors, three alerts, two logs with samples, the MacBook in the computers), a sensor service "not set up", the logs folder
  in Anna's Documents, a pretended cloud for the devices pictures, pinned clock 30.11.2026 14:32, version 1.0.0, computer ANNA-PC:
  `setup-{welcome,options,progress,finish,update,uninstall}`, `main-{overview,sensors,sensors-compact,sensor}`,
  `main-{system,system-cpu,system-memory,system-drives}`, `main-{logs,log,log-statistics,log-start}`, `main-{alerts,alert}`,
  `main-{devices-connect,devices,device}`, `main-{settings,settings-compact,settings-tray,settings-logs,settings-sensors}`,
  `main-{cloud,cloud-code,about,folded}`, `compact-{small,medium,large}`, `toast` – each `-light.png` and `-dark.png` – and
  `tray-icon-windows.png`, `tray-icon-macos.png`, `tray-values.png` (75 files). A new page: add it to `Snapshot.cs` (and `FileNames`) – and
  look at the pictures. (The exe is a WinExe: its output shows only when redirected to a file.)
- `ThixSense.exe --self-test <report>` checks the published (trimmed) program: JSON (settings, update manifest, MatCloud contract), SQLite with
  every entity (SampleData), the demo source and one tick of the hub, the install options, the token store, COM shortcut, every page and form,
  the compact view, a value icon, the setup window, the problem report. CI runs it and then `--sensors-report` on the runner.
- **The MatCloud contract** (`src/ThixSense.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/ThixSense.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged` holds it. ThixSense uses
  contract 1.18.0 (`CloudApps.Sense`).
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Sensoren", "{0} sensors", n)`
  in `src/ThixSense` (global static using of `MatDesktop.MatLanguage`), the same in `src/ThixSense.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in
  AXAML. `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`; `App.LanguageForTests` first) sets the cultures of the process;
  `Program.Main` starts with `MatRestart.WaitForPrevious`; the row Sprache under Erscheinungsbild saves the setting and offers "Jetzt neu starten".
  Values a person reads follow the culture (`SensorFormat.Culture`, `MatLanguage.Culture`; `Ui.TryParseNumber` swaps comma and point where the
  culture writes a decimal point). **Sensor names:** LHM's names are shown as LHM writes them in English and through `SensorMapping.GermanName`'s
  table in German; the names ThixSense makes (numbered cores, macOS SMC/HID/IOReport names, the demo computers) are pairs; hardware models are data.
  The elevated job carries the language of the program (`ElevatedJob.Language`) and answers in it. Data stays as it is: the CSV of a log (its
  header, `SensorFormat.German` for the decimal comma, `U/min`), names saved in logs and alerts, the folders on the disk (`ThixSense-Protokolle`,
  `Sensordienst`), the sensor service's registration (`DisplayName`, `Description`), its pipe protocol and what the LocalSystem service writes,
  `--sensors-report` and the setup's command line errors, problem reports. The default name of a log and the sample data are made in the
  language of the program. The self test runs in German.
- **MatDesktop** (`src/ThixSense/MatDesktop/`) is a COPY from MatDesign (0.6.8): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
  The menu of the program on macOS (`DisableDefaultApplicationMenuItems` in ThixSense's own `MacOSPlatformOptions` – never `UseMatAppMenu`, Avalonia
  keeps only the last options of a type –, `MatAppMenu.Install` in `App.Initialize`): "Über ThixSense" opens Über and "Einstellungen …" (⌘,)
  Einstellungen of the main window (`App.ShowMainWindow`: shown again when it was hidden), "ThixSense beenden" (⌘Q) is `RequestExitAsync` like
  "Beenden" of the menu bar icon (a running log ends cleanly).
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixSense/Assets`
  (see branding/README.md).
- `THIXSENSE_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixSense.app` (Dock icon, usage descriptions for Documents/Desktop/Downloads – where logs and reports may
  go –, ad-hoc signature), the update zip and the dmg. Whether the app shows in the Dock is not in Info.plist: "Anwendung ins Tray minimieren"
  decides at run time (`TrayBehavior`).
- **Linux** (x86-64): `scripts/package-linux.sh` builds `ThixSense-linux-x64.tar.gz` with its `install.sh` (no root, `~/.local/opt/ThixSense`;
  the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an empty desktop in the CI job `linux`.
  `Sensors/Linux/LinuxSensors` reads what the kernel tells (/sys/class/hwmon, no rights, no service); fans and voltages need the module of the
  mainboard (`sensors-detect`). The three scripts and `LinuxApp.cs` are COPIES from MatLauncher (`tools/linux`; package, places and limits: its
  docs/LINUX.md): never edit them here, change them there and run `node tools/linux/copy.mjs ../ThixSense`.

## Map

```
src/ThixSense.Core     (no UI) models, sensor sources, system summary, business layer (static classes), infrastructure, native code
  MatCloud/            COPY of MatCloud's contract 1.18.0 (CloudApps.Sense, the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Models/              Sensors (HardwareKind, SensorKind, SensorRole, HardwareInfo, SensorInfo, SensorCatalog, SensorStats, SensorValue,
                       SourceState, SourceStatus, SensorSnapshot, SensorUnits), SystemSummary (+ Os/Computer/Cpu/Gpu/Memory(+Module)/Motherboard/
                       Drive/Display/NetworkAdapter/Battery summaries), Entities (SenseEntity, AlertRule + AlertInput, LogSession + LoggedSensor,
                       ComputerEntry, SensorPreferences + SensorPreference + CompactOptions, SyncState), AppSettings (+ CompactWindowSettings,
                       SensorTableSettings, TraySettings, LoggingSettings, CloudSettings; the main window WindowX / WindowY / WindowWidth /
                       WindowHeight / WindowMode – MatDesktop's MatWindowPlacement, only SettingsService.Remember writes it), DataPalette, InstallerConfig (+ InstallChoices,
                       SetupRequest), BusinessException
  Sensors/             ISensorSource, NullSensorSource ("Keine Sensorquelle"), DemoSensorSource (Desktop ANNA-PC / MacBook ANNAS-MACBOOK: a
                       deterministic function of the time, summaries), SensorSources (Create(demo): demo, Windows, macOS or none; IsDemoRequested)
    Windows/           WindowsSensors (Create; RunService = "--sensor-service [--console]"; CheckServiceSoon), WindowsSensorSource (LHM in process
                       + the service on top; looks for the service every 30 s in the background; WindowsRoleContext), RawSensorSource (LHM's words
                       → the hub's catalog), RawCatalog (RawHardware, RawSensor, RoleContext), SensorMapping (pure: kinds, order, German names,
                       derived sensors, roles), ServiceSensorSource (pipe client; trusts only the service's process), SensorProtocol (JSON lines,
                       v1: hello, catalog, poll), SensorPipeServer (ACL, FirstPipeInstance, 64 clients, idle timeout, per-account limit),
                       CpuCounterReader (Energy Meter, Actual Frequency), DriveSensorReader (drives without rights; checks every 5 s),
                       HardDiskGuard (never wakes an idle HDD), PawnIo (PawnIoRelease pinned 2.2.0, PawnIoState), ServiceMachine (what the
                       elevated job does besides sc.exe; fake in tests), SensorsReport ("--sensors-report", namespace Sensors: any platform),
                       RepeatedFailures, RetrySchedule
      Lhm/             (Windows build only) LhmReader (one LHM Computer, cadence per hardware), LhmSensorSource (LHM + the two readers above, real
                       adapters, retried 1, 2, 4 … 15 min), SensorServiceHost + SensorWindowsService (the service: poll thread, ServiceState, pipe)
      Native/          WindowsNative (LibraryImport), CpuTopology, NetworkInterfaces (GetIfTable2, GetBestInterface), PdhQuery, PhysicalDrives
                       (IOCTLs), ServiceControl (SCM query)
    Mac/               MacSensors (Create), MacSensorSource (guarded areas, cadence, sleep), MacSensorGroup (IMacSensorGroup, MacTick,
                       MacSourceStatus), MacPlatform (chip family/tier, Rosetta, VM), MacCatalogBuilder, MacSensorRoles, MacSensorMath (pure),
                       CounterWindow; areas: MachSensors + MachCounters, SmcSensors + AppleSmc + SmcValue + SmcKeyCatalog, HidSensors +
                       HidTemperatureReader, IOReportSensors + IOReport + SocMetrics, GpuSensors + GpuStatistics, DiskSensors + DiskCounters,
                       NetworkSensors + NetworkCounters, BatterySensors + BatteryReader, MacCpuClusters; native: MacNative, CoreFoundation,
                       IORegistry, Sysctl
  SystemInfo/          WindowsSystemInfo (+ Windows/SmbiosReader, SmbiosMemoryTable (ranks, slots …; pure), WindowsDevices,
                       WindowsSummaryMapping), MemoryVendors (JEDEC numbers), MacSystemInfo (+ Mac/MacSystemFacts,
                       SystemProfiler, SystemProfilerParser, MacProfile, MacSummaryBuilder)
  Business/            SensorHub (thread, stats, history, Updated, discover again, never crashes; evaluates the alerts after each tick),
                       SensorFormat (German values, °C/°F, units, rates, names), AlertService (CRUD + Evaluate + Fired), LogService (Start/Stop,
                       CSV writer, statistics, packed samples, ReadSamples, Export, StartWithApp), ComputerService (ThisComputerId, status sharing,
                       list, delete), SensorPreferenceService (names, hidden, favourites, tray ≤ 4, compact options), SystemInfoService (Get,
                       TryGet, GetAsync, Refresh, Report, UseSummary), SensorServiceManager (status, install/update/remove service and PawnIO,
                       uninstall; RunElevated), ElevationService (UAC job with its hash, RunHost), ReportService, SenseSyncItems, SyncService,
                       SettingsService, AccessPolicy, AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle,
                       SampleData, DataEvents
  Infrastructure/      SenseStore (SQLite sense.db: AlertRule, LogSession, ComputerEntry, SensorPreferences – all synced; EntityKind(s)),
                       SettingsStore, TokenStore (DPAPI / Keychain), CloudClient, AppPaths, AppInfo, AppClock, Log, ProblemReports, ProcessRunner
  Platform/            FileSystemActions, WindowActivation, Windows/ShellLink, Mac/ObjC, Mac/MacTrash
src/ThixSense          (Avalonia app)
  Program / App        Program: service, elevated job, sensors report (no Avalonia), snapshot (headless); App: self test, setup mode, single instance,
                       tray, sync, status sharing, the hub (demo with "--demo"), the summary in the background, alert notifications (TRAY-04),
                       compact view at start, problem reports, updates, a clean exit (the log ends with its statistics)
  TrayBehavior         "Anwendung ins Tray minimieren" (AppSettings.MinimizeToTray, installer.json `minimizeToTray` – on by default –,
                       `--minimize-to-tray=yes|no`, Einstellungen › Allgemein): on – the tray icon, the X hides the window, a start in the
                       background stays hidden ("Im Infobereich starten" still decides the sign-in), macOS: in the Dock only while the window is
                       open (NSApplication activation policy, objc) –; off – no icon in the tray at all (also no value icons:
                       TrayIcon.ShowsValueIcons; "Im Infobereich starten" hidden, the tab Infobereich says why), closing ends ThixSense
                       (MainWindow.ExitRequested → App.ExitApplication, the clean end), every start shows the window, an ordinary Dock app;
                       ApplyTrayIcon on SettingsService.Changed. The same option in every Thix app (MatLauncher asks it).
  MainWindow           starts where it was (MatWindow.RestorePlacement: off the screens connected now centred in its default size, maximised
                       or full screen again on the screen where it was – else the primary one – with normal bounds that fit; PlacementChanged →
                       SettingsService.Remember); MatTitleBar (middle: the running log with its time, else the source state; "Kompaktansicht" at its right), MatNav:
                       Übersicht, Sensoren, System, Protokolle, Warnungen, Geräte, Einstellungen; foot: cloud state, version = About;
                       keys Ctrl/Cmd+1…6 (sections), +Comma (settings), +B (fold), +K (compact view), F5 (ISensePage.Refresh);
                       ShowSensor/ShowLog/ShowAlert/ShowNewAlert open an item from anywhere; its own close goes through CloseToTrayOrExit
                       (hide into the tray, or ExitRequested with "Anwendung ins Tray minimieren" off)
  Pages/               OverviewPage (tiles per hardware group, favourites, source hint), SensorsPage (+ SensorDetailView: Verlauf | Einstellungen |
                       Warnungen), SystemPage (SummaryView, Bericht kopieren / speichern, Neu einlesen), LogsPage (running log card; + LogForm:
                       Diagramm | Statistik | Allgemein; + LogStartForm), AlertsPage (+ AlertForm, FormResult), DevicesPage (+ DeviceDetail),
                       SettingsPage (axaml + SettingsPage.Sensors.cs: Allgemein | Kompaktansicht | Infobereich (macOS: Menüleiste) | Protokolle |
                       Sensoren | Cloud | Updates | Erweitert), AboutPage
  Controls/            SensorTree (+ GroupHeader, SensorRow), DataTable (+ TableColumn, TableGroup, Pager), ListToolbar, PageLayout + FormFields,
                       ActionBar, IconLabel, InfoBar, FormErrors, StatTile, TilePanel, SummaryView (the summary tabs, also in DeviceDetail),
                       LineChart (+ ChartSeries; zoom), Sparkline, ChartPaint, ChartScale, DataColors, HubFollower (follows the hub while shown)
  Compact/             CompactWindow (+ CompactItem, CompactLook): borderless, always in front, favourites, three sizes, 1–3 columns, its menu;
                       its remembered place is taken only when the whole window lies on the screens connected now (MatWindowPlacement.IsVisible),
                       else the top right of the main screen
  Tray/                TrayIcon (menu: favourites' values, Kompaktansicht, Protokoll starten/stoppen, Einstellungen, Log-Ordner öffnen, update,
                       Beenden; tooltip = source / running log), TrayValueIcon (+ TrayValueIcons: up to four value icons)
  Setup/ Dialogs/      ThixSenseSetup (Windows: install, update, uninstall incl. the sensor service), ConfirmDialog, ProblemReportDialog
  LogActions           start/stop a log off the UI thread; Texts (the words only the UI needs, in pairs; names of kinds and roles: SensorFormat);
                       Ui (helpers); UiWatchdog (hang reports); UpdateCoordinator (45 s after start, every 6 h, full auto update); SelfTest; Snapshot
  MatDesktop/          COPY of MatDesign's MatDesktop 0.6.8
tests/ThixSense.Tests  SensorTests, CoreTests, LogTests, SyncTests, PlatformTests, WindowsTests, MacTests (+ Fixtures/mac), UiTests, SensorUiTests,
                       LogAlertUiTests, SettingsDevicesUiTests, CompactTrayUiTests, NarrowWindowUiTests, SystemSummaryUiTests, ExitUiTests,
                       LanguageTests; GermanTexts, TestData, UiHarness, FakeCloud = MatCloud's general sync in memory, Repository
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, little nesting.
- **Business layer = static classes.** UI never touches SenseStore, a sensor, files, registry or HTTP; validation **and permission checks**
  (AccessPolicy) live in the business layer. Errors are `BusinessException(message, field)`; forms show them at the `MatFormField` whose
  `FormErrors.Field` is that field (`PageLayout.ShowError` also switches to its tab).
- **Sensors:** every value is kept in the base unit of its kind (°C, %, MHz, W, V, A, RPM, …, B/s); only `SensorFormat` converts for people (°F,
  scaled rates). Sensor keys are stable per computer (Windows: LHM's identifiers, also for the values ThixSense reads itself; macOS: `smc/…`,
  `hid/…`, `ioreport/…`, `mach/…` …); roles mark the few sensors that mean the same on every computer (alerts by role, device tiles). The hub
  polls on its own thread; its `Updated` event comes on that thread – the UI posts (`HubFollower`). A source never ends the app: exceptions are
  logged, the next tick discovers again. Native code checks every pointer, type and format before it uses it (a crash cannot be caught).
- **The app never runs elevated itself.** Only the Windows sensor service needs rights (LocalSystem, PawnIO), installed through
  `ElevationService` (UAC, the job file's SHA-256 on the command line) into `%ProgramFiles%\ThixSense\Sensordienst` – the job checks that the
  folders are writable by administrators only, copies its own program file (never a path from the job) and downloads only the pinned PawnIO
  (size + SHA-256). Never a SYSTEM service from a folder the user can write. The pipe protocol is read-only. Never log tokens.
- **Relational rules** (SQLite): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`,
  `UpdateState` (0 deleted, 1 created, 2 updated); `SyncId` is the GUID in the cloud; tombstones until the cloud has them.
- **Sync rules:** general sync of MatCloud, app `sense`; collections `alerts`, `logs`, `computers`, `preferences` (SenseSyncItems, one code for
  all kinds); last writer wins by UpdatedAt; deletes leave a tombstone. `ComputerEntry` and `SensorPreferences` are keyed by the computer id
  and written only by that computer. **No path and no secret of this computer goes to the cloud:** the CSV file of a log is
  `AppSettings.LogFiles` (`[JsonIgnore] LogSession.FileName`); samples go only gzip-packed up to `LogService.MaxSyncedSampleBytes` (1 300 000
  bytes) and only while the whole record fits `SyncContract.MaxDataLength` (2 000 000 characters) – else the log goes without them. The history
  of values is never synced. The system summary holds nothing identifying (no serial number, UUID, MAC or IP address).
- **UI rules:** toolbar above lists (search, filter, sort) – `ListToolbar`; tables with `DataTable` (pagination below when there is more than one
  page); actions below, left-aligned, positive to negative, delete with a gap (`PageLayout.Delete()`); a list page and one create/update page with
  delete; tabs for areas of one item; hide what does not apply; tiles keep their distance; About from the version bottom left; no command
  palette. **Chrome colours only from MatDesktop's theme** (`Mat.*` resources, `Themed(...)`); the one value ThixSense gives is its accent
  `#E11D48`; data colours (charts) from `DataColors`. `UiTests.No_window_writes_a_colour_of_its_own` holds it. Several instances of a page must work.
  Long work (starting, stopping, reading and exporting logs, reading the summary) runs off the UI thread (`LogActions`, `Task.Run`,
  `Ui.RunInBackground`, `SystemInfoService.TryGet/GetAsync`).
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()` and `[SupportedOSPlatform]`. macOS cannot be checked
  from Windows: CI builds and tests it, the owner tries it on a Mac (`docs/MACOS-CHECKS.md`). Real sensors cannot be tested in CI beyond its VMs:
  the owner tries them on his computers; tests use the demo.
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor. CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261202` (main), nightly `nightly-43-20261202` (dev), local `local-20261202` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixSenseSetup.exe`, self test, sensors report), macOS
  (`macos-15-intel`: test, publish osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish (manifest `thixsense-update.json` with `installer`,
  rolling releases `release-channel` / `nightly-channel`, versioned release `v<version>` on main). GitHub Actions must be enabled for the
  repository (Settings › Actions › General) before the first push builds anything; `gh workflow run desktop.yml --ref dev` works before that.
- MatCloud knows the app id `sense` since contract 1.18.0.
