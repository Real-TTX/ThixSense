# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.
The binding design is `docs/DESIGN.md`; the public surface of the business layer is `docs/API.md` (keep it exact when a member changes).

## What ThixSense is

**A hardware monitor for Windows and macOS** – an alternative to HWiNFO (desktop app with a window and a tray / menu bar icon): every sensor of the
computer (temperatures, clocks, loads, power, voltages, currents, fans, drives, network, battery) with **Aktuell / Minimum / Maximum /
Durchschnitt** and a short history, a **system summary**, a **compact view** (small window always in front), **values in the tray / menu bar**,
**logs** (CSV, statistics, charts), **alerts** (rules that notify) and **devices** (every computer of the account through ThixCloud). UI language
German; code, comments and identifiers English.

**ThixCloud** (MatCloud, the cloud of all Thix apps, sibling repository `../MatCloud`, app id **`sense`** since contract 1.18.0, the **general
sync**, no module of its own) carries the alerts, the logs (with their samples when small), the status of every computer and the sensor
preferences of each computer.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), SQLite (Microsoft.Data.Sqlite). The app follows MatDesign's rules DESK, TRAY and SETUP. Accent `#E11D48`.

**State (skeleton round):** scaffolding, models, store, sync, the sensor hub, formatting, the demo source and the business services (alerts, logs,
computers, preferences; system info, sensor service and elevation as stubs) are done and tested. **In work:** the pages (each shows "In Arbeit"),
the compact view, the tray values, the platform sensor sources (Windows: LibreHardwareMonitor + sensor service/PawnIO; macOS: IOKit/IOReport/Mach),
the full SystemInfo readers, the sensor service and its elevated host ("--sensor-service", "--elevated" are not wired into Program yet).

## Build / run / test

- `dotnet build ThixSense.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet run --project src/ThixSense -- --demo` (or `THIXSENSE_DEMO=1`): the app with the demo desktop "ANNA-PC" as its sensor source.
- `dotnet test tests/ThixSense.Tests` – **never a real sensor**: the hub reads `DemoSensorSource` or a scripted source of the test, ticked
  synchronously with `SensorHub.PollOnceForTests()` at pinned times (`AppClock.Pin`); `TestData` gives every test its own data folder, a fixed
  computer id (`ComputerService.UseComputerIdForTests`), the demo desktop's system summary (`SystemInfoService.UseSummary`), tokens in memory, no
  policies, no programs (`ProcessRunner.ForTests`), no UAC (`ElevationService.ForTests`). `SensorTests` (hub stats, reset, history window,
  discovering again, a throwing source, the hub's own thread, the demo computers, formatting incl. °F, alert evaluation), `CoreTests` (store
  round trip of every entity, relational columns, alert CRUD + validation, logs: CSV + statistics + samples + read back + export + delete,
  computers, preferences, settings, policies, system report), `SyncTests` (two computers against `FakeCloud`: an alert shared, changed, deleted
  with tombstone; ComputerEntry, logs with samples, preferences per computer; sign-in), `UiTests` (every page light/dark with the keys, title bar
  state, settings tabs + °F, snapshot, word mark, version, tray, colours, the copies) and `PlatformTests` (setup, autostart, updates).
  `THIXSENSE_SCREENSHOTS=<folder>` keeps the screenshots. Tests take about a minute.
- **Snapshots:** `dotnet run --project src/ThixSense -- --snapshot docs/images` draws every window headless (light, dark, 1x, natural size) with
  the demo desktop as source (ten minutes of ticks before the pictures), `SampleData` (favourites, tray sensors, three alerts, two logs with
  samples, the MacBook in the computers) and pinned clock 30.11.2026 14:32, version 1.0.0, computer ANNA-PC: `setup-*`,
  `main-{overview,sensors,system,logs,alerts,devices,settings,cloud,cloud-code,about,folded}`, `toast`, `tray-icon-{windows,macos}`. A new page:
  add it to `Snapshot.cs` (and `FileNames`) – and look at the pictures. (The exe is a WinExe: its output shows only when redirected to a file.)
- `ThixSense.exe --self-test <report>` checks the published (trimmed) program: JSON, SQLite with every entity (SampleData), the demo source and one
  tick of the hub, the install options, the token store, COM shortcut, every window. CI runs it.
- **The MatCloud contract** (`src/ThixSense.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/ThixSense.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged` holds it. ThixSense uses
  contract 1.18.0 (`CloudApps.Sense`).
- **MatDesktop** (`src/ThixSense/MatDesktop/`) is a COPY from MatDesign (0.2.0): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixSense/Assets`
  (see branding/README.md).
- `THIXSENSE_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixSense.app` (Dock icon, usage descriptions for Documents/Desktop/Downloads – where logs and reports may
  go –, ad-hoc signature), the update zip and the dmg.

## Map

```
src/ThixSense.Core     (no UI) models, sensor sources, business layer (static classes), infrastructure, native code
  MatCloud/            COPY of MatCloud's contract 1.18.0 (CloudApps.Sense, the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Models/              Sensors (HardwareKind, SensorKind, SensorRole, HardwareInfo, SensorInfo, SensorCatalog, SensorStats, SensorValue,
                       SourceState, SourceStatus, SensorSnapshot, SensorUnits), SystemSummary (+ Os/Computer/Cpu/Gpu/Memory(+Module)/Motherboard/
                       Drive/Display/NetworkAdapter/Battery summaries), Entities (SenseEntity, AlertRule + AlertInput, LogSession + LoggedSensor,
                       ComputerEntry, SensorPreferences + SensorPreference + CompactOptions, SyncState), AppSettings (+ CompactWindowSettings,
                       TraySettings, LoggingSettings, CloudSettings), DataPalette, InstallerConfig, BusinessException
  Sensors/             ISensorSource, NullSensorSource ("Keine Sensorquelle"), DemoSensorSource (Desktop ANNA-PC / MacBook ANNAS-MACBOOK: a
                       deterministic function of the time, summaries), SensorSources (Create(demo), IsDemoRequested); next: Windows/, Mac/
  Business/            SensorHub (thread, stats, history, Updated, discover again, never crashes; evaluates the alerts after each tick),
                       SensorFormat (German values, °C/°F, units, rates, names), AlertService (CRUD + Evaluate + Fired), LogService (Start/Stop,
                       CSV writer, statistics, packed samples, ReadSamples, Export, StartWithApp), ComputerService (ThisComputerId, status sharing,
                       list, delete), SensorPreferenceService (names, hidden, favourites, tray ≤ 4, compact options), SystemInfoService (Get,
                       Refresh, Report, UseSummary; full readers in work), SensorServiceManager + ElevationService (stubs), SenseSyncItems,
                       SyncService, SettingsService, AccessPolicy, AutostartService, InstallService, InstallerOptions, UpdateService,
                       MacAppBundle, SampleData, DataEvents
  Infrastructure/      SenseStore (SQLite sense.db: AlertRule, LogSession, ComputerEntry, SensorPreferences – all synced), SettingsStore,
                       TokenStore (DPAPI / Keychain), CloudClient, AppPaths, AppInfo, AppClock, Log, ProblemReports, ProcessRunner
  Platform/            FileSystemActions, WindowActivation, Windows/ShellLink, Mac/ObjC, Mac/MacTrash
src/ThixSense          (Avalonia app)
  App / Program        start-up, setup mode, single instance, tray, sync, the hub (demo with "--demo"), alert notifications (TRAY-04), exit
                       (the log ends cleanly), snapshot and self test modes
  MainWindow           MatTitleBar (middle: the running log with its time, else the source state), MatNav: Übersicht, Sensoren, System,
                       Protokolle, Warnungen, Geräte, Einstellungen; foot: cloud state, version = About; ISensePage.Refresh (F5)
  Pages/               OverviewPage, SensorsPage, SystemPage, LogsPage, AlertsPage, DevicesPage (in work: PageLayout.Page + InfoBar "In Arbeit"),
                       SettingsPage (Allgemein | Cloud | Updates | Erweitert), AboutPage
  Controls/            ListToolbar, DataTable (+ Pager), PageLayout (List, Page, Form, Header, Tab) + FormFields, ActionBar, IconLabel, InfoBar,
                       FormErrors, StatTile, TilePanel, ChartPaint, DataColors
  Tray/ Setup/ Dialogs/  TrayIcon (Open, Settings, log folder, update, Quit; tooltip = source / running log), ThixSenseSetup, ConfirmDialog,
                       ProblemReportDialog
  Texts                the German words that only the UI needs (names of kinds and roles: SensorFormat)
tests/ThixSense.Tests  SensorTests, CoreTests, SyncTests, UiTests, PlatformTests; FakeCloud = MatCloud's general sync in memory; TestData
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, little nesting.
- **Business layer = static classes.** UI never touches SenseStore, a sensor, files, registry or HTTP; validation **and permission checks**
  (AccessPolicy) live in the business layer. Errors are `BusinessException(message, field)`; forms show them at the `MatFormField` whose
  `FormErrors.Field` is that field (`PageLayout.ShowError` also switches to its tab).
- **Sensors:** every value is kept in the base unit of its kind (°C, %, MHz, W, V, A, RPM, …, B/s); only `SensorFormat` converts for people (°F,
  scaled rates). Sensor keys are stable per computer; roles mark the few sensors that mean the same on every computer (alerts by role, device
  tiles). The hub polls on its own thread; its `Updated` event comes on that thread – the UI posts. A source never ends the app: exceptions are
  logged, the next tick discovers again.
- **The app never runs elevated itself.** Only the Windows sensor service needs rights (LocalSystem, PawnIO), installed through
  `ElevationService` (UAC) into `%ProgramFiles%\ThixSense\Sensordienst` – never a SYSTEM service from a folder the user can write. Never log tokens.
- **Relational rules** (SQLite): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`,
  `UpdateState` (0 deleted, 1 created, 2 updated); `SyncId` is the GUID in the cloud; tombstones until the cloud has them.
- **Sync rules:** general sync of MatCloud, app `sense`; collections `alerts`, `logs`, `computers`, `preferences` (SenseSyncItems, one code for
  all kinds); last writer wins by UpdatedAt; deletes leave a tombstone. `ComputerEntry` and `SensorPreferences` are keyed by the computer id
  and written only by that computer. **No path and no secret of this computer goes to the cloud:** the CSV file of a log is
  `AppSettings.LogFiles` (`[JsonIgnore] LogSession.FileName`); samples go only packed and ≤ 1.5 MB. The history of values is never synced.
- **UI rules:** toolbar above lists (search, filter, sort) – `ListToolbar`; tables with `DataTable` (pagination below when there is more than one
  page); actions below, left-aligned, positive to negative, delete with a gap (`PageLayout.Delete()`); a list page and one create/update page with
  delete; tabs for areas of one item; hide what does not apply; tiles keep their distance; About from the version bottom left; no command
  palette. **Chrome colours only from MatDesktop's theme** (`Mat.*` resources, `Themed(...)`); the one value ThixSense gives is its accent
  `#E11D48`; data colours (charts) from `DataColors`. `UiTests.No_window_writes_a_colour_of_its_own` holds it. Several instances of a page must work.
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()`. macOS cannot be checked from Windows: CI builds
  and tests it, the owner tries it on a Mac. Real sensors cannot be tested in CI: the owner tries them on his computers; tests use the demo.
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor. CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261202` (main), nightly `nightly-43-20261202` (dev), local `local-20261202` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixSenseSetup.exe`, self test), macOS (test, publish
  osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip), publish (manifest `thixsense-update.json` with `installer`, rolling releases
  `release-channel` / `nightly-channel`, versioned release `v<version>` on main). GitHub Actions must be enabled for the repository
  (Settings › Actions › General) before the first push builds anything; `gh workflow run desktop.yml --ref dev` works before that.
- MatCloud knows the app id `sense` since contract 1.18.0.
