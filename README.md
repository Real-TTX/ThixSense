<p align="center"><img src="branding/png/thixsense-full.png" alt="ThixSense" width="420"></p>

# ThixSense

Der Hardware-Monitor für Windows, macOS und Linux (C#, Avalonia mit MatDesktop) – eine Alternative zu HWiNFO:

- **Jeder Sensor** deines Computers – Temperaturen, Takt, Last, Leistung, Spannungen, Ströme, Lüfter, Laufwerke, Netzwerk und Akku – mit
  **Aktuell, Minimum, Maximum und Durchschnitt** und dem Verlauf der letzten Minuten
- **Übersicht** mit Kacheln für Prozessor, Grafikkarte, Arbeitsspeicher, Laufwerke, Netzwerk und Akku, darunter deine Favoriten
- **System:** woraus der Computer besteht (wie die „Summary“ von HWiNFO) – als Bericht zum Kopieren oder Speichern
- **Kompaktansicht:** ein kleines Fenster immer im Vordergrund mit deinen Favoriten
- **Werte im Infobereich** (Windows) bzw. **in der Menüleiste** (macOS): im Menü des Symbols und auf Wunsch als eigene kleine Symbole
- **Protokolle** als CSV mit Statistik und Diagrammen, **Warnungen** mit Mitteilung, °C oder °F, deutsche Zahlen („4.812 MHz“, „65,3 W“)
- **Geräte:** mit der MatCloud siehst du alle deine Computer an einem Ort – mit ihren Werten und woraus sie bestehen

Unter Windows liest ThixSense ohne Administratorrechte, was Windows dafür hergibt; für Temperaturen und Spannungen des Prozessors, die Lüfter
des Mainboards und SMART richtest du einmal den **Sensordienst** ein. Unter macOS braucht ThixSense weder Dienst noch Administratorrechte.

![Übersicht: Prozessor, Grafikkarte, Arbeitsspeicher, Laufwerke, Netzwerk und die Favoriten](docs/images/main-overview-light.png)

## Screenshots

| Sensoren | Ein Protokoll |
|---|---|
| ![Jeder Sensor mit Aktuell, Minimum, Maximum, Durchschnitt und Verlauf](docs/images/main-sensors-dark.png) | ![Diagramm eines Protokolls: Temperaturen und Leistung über 42 Minuten](docs/images/main-log-light.png) |

| System | Eine Warnung |
|---|---|
| ![Woraus der Computer besteht, in Tabs](docs/images/main-system-light.png) | ![Grafikkarte über 83 °C für 30 Sekunden](docs/images/main-alert-dark.png) |

| Geräte | Einstellungen › Sensoren |
|---|---|
| ![Jeder Computer des Kontos mit seinen wichtigsten Werten](docs/images/main-devices-light.png) | ![Quelle, Zustand und der Sensordienst unter Windows](docs/images/main-settings-sensors-light.png) |

| Kompaktansicht | Werte im Infobereich |
|---|---|
| ![Sechs Favoriten mit Wert, Minimum, Maximum und Verlauf](docs/images/compact-medium-dark.png) | ![Werte als eigene Symbole im Infobereich](docs/images/tray-values.png) |

## Was ThixSense kann

- **Übersicht:** eine Kachel je Hardware, die dein Computer hat – Prozessor (Temperatur, Auslastung, Leistung, Takt, Lüfter, Mainboard),
  Grafikkarte, Arbeitsspeicher, Laufwerke, Netzwerk und Akku –, mit Verlauf; darunter die Favoriten. Liest die Quelle nicht alles (Windows ohne
  Sensordienst), sagt ein Hinweis, was fehlt, und führt zu Einstellungen › Sensoren.
- **Sensoren:** die Tabelle wie bei HWiNFO, gruppiert nach Hardware (Gruppen klappen ein und bleiben es), mit Suche, Filtern (Hardware, Art,
  „Nur Favoriten“, „Ausgeblendete zeigen“), Reihenfolge, engen Zeilen („Kompakt“) und einem Verlauf je Sensor. Der Stern macht einen Sensor zum
  Favoriten; sein Menü: Umbenennen, Favorit, Im Infobereich, Ausblenden, Warnung anlegen, Kopieren. „Statistik zurücksetzen“ beginnt Minimum,
  Maximum und Durchschnitt neu. Ein Klick öffnet den Sensor: Verlauf als Diagramm, seine Einstellungen und die Warnungen, die ihn beobachten.
- **System:** Prozessor (Kerne, Threads, Takt, Caches, Sockel, Befehlssätze), Grafik, Speicher und Module (Ranks, Takt, Bauform, ECC, Spannung,
  freie Steckplätze), Mainboard und BIOS, Laufwerke,
  Bildschirme, Netzwerk, Betriebssystem und Akku – „Bericht kopieren“, „Bericht speichern …“, „Neu einlesen“. Seriennummern, UUIDs, MAC- und
  IP-Adressen stehen nie darin.
- **Protokolle:** die Werte aller (nicht ausgeblendeten) Sensoren, der Favoriten oder gewählter Hardware in einem eigenen Intervall
  (Standard 2 s) als CSV – Trennzeichen `;`, Dezimalkomma wählbar, UTF-8, Ortszeit mit Millisekunden und dieselbe Zeit in UTC. Ein Größenlimit
  (Standard 200 MB) beendet ein Protokoll sauber; auf Wunsch startet eines mit ThixSense. Ein Protokoll zeigt bis zu acht Sensoren als
  Diagramme (eines je Einheit, Ziehen vergrößert einen Bereich), seine Statistik je Sensor und lässt sich als CSV exportieren. Endet ThixSense
  hart (Absturz, Stromausfall), bekommt das Protokoll beim nächsten Start sein Ende und seine Statistik aus der Datei.
- **Warnungen:** eine Regel nach Art auf jedem Computer („CPU-Temperatur über 90 °C“) oder für einen Sensor dieses Computers – über oder unter
  einer Grenze, mindestens so lange (Standard 10 s), danach eine Pause (Standard 15 Minuten); mit Mitteilung, auf Wunsch startet ein Protokoll.
- **Geräte:** jeder Computer deines Kontos mit Zustand, Prozessor, Grafik, Speicher und Akku, wie er sie zuletzt geteilt hat; ein Doppelklick
  zeigt, woraus er besteht. „Jetzt teilen“ schreibt den Zustand dieses Computers sofort, „Entfernen“ nimmt einen anderen aus der Liste.
- **Kompaktansicht:** rahmenlos, auf Wunsch immer im Vordergrund, durchscheinend (Deckkraft 60–100 %), drei Größen, ein bis drei Spalten,
  Grafiken, Minimum und Maximum, die Hardware – das meiste auch im Menü per Rechtsklick. Sie merkt sich ihren Platz (liegt er nicht mehr ganz auf einem Bildschirm, startet sie oben rechts); `Strg`/`⌘` + `K` öffnet
  und schließt sie.
- **Infobereich / Menüleiste:** das Menü des Symbols zeigt die Werte deiner ersten sechs Favoriten, „Kompaktansicht“ und „Protokoll starten“
  bzw. „stoppen“; bis zu vier Sensoren stehen mit „Werte als Symbole“ als eigene Symbole daneben.

## Sensorquellen

| System | Quelle |
|---|---|
| Windows | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) im Programm, ohne Administratorrechte: Auslastung, Takt, Arbeitsspeicher, Grafikkarte, Netzwerk (nur echte Adapter), Akku; dazu aus Windows' eigenen Schnittstellen die Leistung und den Takt des Prozessors (wo Windows sie misst) und die Laufwerke (Temperatur, NVMe-Zustand, Aktivität, Datenrate). Mit dem **Sensordienst**: Temperaturen und Spannungen des Prozessors, die Lüfter und Fühler des Mainboards, SMART. |
| macOS | SMC (Temperaturen, Lüfter, Leistung, Spannungen, Ströme), IOHID (Temperaturen von Apple Silicon), IOReport (Leistung und Takt von CPU, GPU, Neural Engine und DRAM auf Apple Silicon), Mach (Last, Speicher wie in der Aktivitätsanzeige), Grafik, Laufwerke, Netzwerk und Akku – ohne Administratorrechte, ohne Dienst. |
| Demo | `ThixSense --demo` oder `THIXSENSE_DEMO=1`: der Beispielrechner „ANNA-PC“ (AMD Ryzen 9 7950X, NVIDIA GeForce RTX 4080, ASUS ROG STRIX X670E-E mit Nuvoton NCT6799D, 64 GB DDR5, zwei NVMe, 2,5-GbE) – simuliert, ruhig schwankende Werte; dazu ein MacBook Pro mit M3 Pro und Akku für Tests und Bilder. |

### Der Sensordienst (Windows)

**Warum:** Die Temperaturen und Spannungen des Prozessors und die Lüfter des Mainboards (SuperIO, Embedded Controller) liegen in Registern, die
nur ein Treiber lesen darf – LibreHardwareMonitor nutzt dafür den Treiber [PawnIO](https://github.com/namazso/PawnIO) –, und die SMART-Werte
von SATA-Laufwerken gibt Windows nur mit Administratorrechten heraus. ThixSense selbst läuft nie mit Administratorrechten – deshalb liest ein
kleiner Windows-Dienst diese Werte und gibt sie ThixSense weiter.

- **Einrichten:** Einstellungen › Sensoren › „Einrichten …“ – eine Rückfrage der Benutzerkontensteuerung. Der Dienst „ThixSense Sensordienst“
  ist dasselbe Programm (`ThixSense.exe --sensor-service`), läuft als LocalSystem, startet verzögert mit Windows und nach einem Fehler neu. Er
  liegt in `%ProgramFiles%\ThixSense\Sensordienst`, wo nur Administratoren schreiben dürfen – ThixSense prüft das, bevor es etwas kopiert, und
  kopiert nur sich selbst dorthin. Sein Log liegt in `%ProgramFiles%\ThixSense\Sensordienst\logs`.
- **PawnIO** wird nur installiert, wenn es fehlt: ThixSense lädt dann das signierte Original-Setup von PawnIO 2.2.0 aus dem offiziellen
  GitHub-Release herunter, prüft Größe und SHA-256 und startet es erst dann. Ein PawnIO ab 2.0, das ein anderes Programm installiert hat, bleibt
  unangetastet; ein älteres meldet ThixSense als veraltet.
- **Nur lesend:** ThixSense holt die Werte über die lokale Named Pipe `ThixSense.Sensors` (aus dem Netzwerk nicht erreichbar) und vertraut ihr
  nur, wenn wirklich der Dienst am anderen Ende ist. Über die Pipe lässt sich nichts ändern; jedes Benutzerkonto am Computer darf die Werte lesen.
- **Ohne Neustart:** ThixSense findet den eingerichteten Dienst von selbst und schaltet um; fällt er aus, liest ThixSense wieder allein weiter.
- **Aktualisieren, „PawnIO einrichten …“, Entfernen** (PawnIO bleibt) und **„PawnIO entfernen …“** (nur ein PawnIO, das ThixSense installiert
  hat) stehen am selben Ort. Wer ThixSense deinstalliert, entfernt damit auch den Dienst und das PawnIO, das ThixSense installiert hat (eine
  Rückfrage).
- Die Richtlinie `DisableSensorService` verbietet das Einrichten (Entfernen bleibt möglich).

## Installation

Fertige Builds liegen unter [Releases](https://github.com/Real-TTX/ThixSense/releases): `release-channel` hat immer den neuesten Build von
`main`, `nightly-channel` den neuesten von `dev` (Vorabversion), und jeder Release-Build bekommt dazu ein eigenes Release `v<version>`.

- **Windows:** `ThixSenseSetup.exe` installiert ThixSense ohne Administratorrechte für dein Benutzerkonto nach `%LocalAppData%\Programs\ThixSense`.
  Die Exe ist zugleich ihr eigenes Setup: Starten installiert oder aktualisiert, „Installierte Apps“ deinstalliert.
- **macOS:** `ThixSense-macOS-arm64.dmg` (Apple Silicon) oder `ThixSense-macOS-x64.dmg` (Intel) öffnen und ThixSense in „Programme“ ziehen
  (im Release `v<version>` heißen sie `ThixSense-<version>-macOS-arm64.dmg` usw.). Die `.zip` daneben sind für die Updates.
- **Linux** (x64): `ThixSense-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

Das Setup unter Windows bietet einen Autostart bei der Anmeldung an (unter macOS: Einstellungen › Allgemein › „Bei der Anmeldung starten“).
ThixSense startet dann ohne Fenster im Infobereich bzw. in der Menüleiste („Im Infobereich starten“) und liest die Sensoren für Protokolle und
Warnungen. Das Fenster zu schließen versteckt es nur; ganz beenden geht über „Beenden“ im Symbol – ein laufendes Protokoll wird dabei sauber
abgeschlossen, ebenso beim Abmelden oder Herunterfahren.

**Anwendung ins Tray minimieren** (Einstellungen › Allgemein, auch beim Installieren gefragt, an als Standard): an – so wie oben, auf dem Mac
steht ThixSense nur bei offenem Fenster im Dock, sonst nur in der Menüleiste. Aus – kein Symbol im Infobereich (auch keine Werte als Symbole),
Schließen beendet ThixSense (ebenso sauber wie „Beenden“), jeder Start zeigt das Fenster, auf dem Mac ein normales Programm im Dock.

Tray-Standard (entschieden 13.12.2026): ins Tray minimieren an, Autostart an; „Im Infobereich starten“ bleibt eine eigene Einstellung (an, wirkt nur mit dem Tray). Fehlt der Wert in einer bestehenden Installation, gilt der Standard „an“.

Ohne Fenster (für Skripte, Intune und Ähnliches):

| Befehl | Wirkung |
|---|---|
| `ThixSenseSetup.exe --quiet [--start]` | installiert mit den Standardoptionen (`--start`: startet ThixSense danach im Infobereich) |
| `ThixSenseSetup.exe --update` | installiert oder aktualisiert still und startet ThixSense im Infobereich |
| `ThixSense.exe --uninstall [--quiet]` | deinstalliert samt Sensordienst; Warnungen, Protokolle und Einstellungen bleiben, wenn du nichts anderes wählst |
| Optionen | `--desktop-shortcut=yes\|no`, `--autostart=yes\|no`, `--automatic-updates=yes\|no`, `--minimize-to-tray=yes\|no`; ein unbekannter Wert bricht mit Code 2 ab |

### Updates (OTA)

Jeder Kanal hat ein mitlaufendes Release: `release-channel` für den Branch `main` und `nightly-channel` für `dev`. Darin liegt
`thixsense-update.json` mit Version, Build-Nummer und SHA-256 jedes Pakets.

ThixSense prüft 45 Sekunden nach dem Start und danach alle 6 Stunden. Es lädt eine neue Version im Hintergrund und prüft die Prüfsumme.
Mit „Updates automatisch installieren“ (Full-Auto-Update, Standard) installiert ThixSense ohne Rückfrage – aber nie, während ein Protokoll läuft
oder du das Fenster benutzt; es versucht es dann später noch einmal. Eine Version, deren Installation fehlgeschlagen ist, wird nicht von selbst
wiederholt. Unter Einstellungen › Updates geht es auch von Hand; ein laufendes Protokoll wird dabei sauber abgeschlossen. Unter macOS kann
sich ThixSense nicht aus dem DMG heraus oder in einem Ordner ersetzen, in den dein Konto nicht schreiben darf – es sagt dann, was zu tun ist
(ThixSense in „Programme“ ziehen). Lokale Builds aktualisieren sich nie selbst.

### Richtlinien

Administratoren können per Richtlinie eingreifen. Unter Windows liegt sie in `HKLM\SOFTWARE\Policies\ThixSense` (DWORD 1), unter macOS im
Konfigurationsprofil `info.schmoldt.thixsense` (`/Library/Managed Preferences`, Wert `true` oder 1):

- `LockConfiguration` sperrt die Einstellungen (Warnungen und Protokolle bleiben möglich).
- `DisableCloud` schaltet die Synchronisierung ab – nichts verlässt den Computer.
- `DisableUpdates` schaltet die Updates ab.
- `DisableLogging` verbietet Sensorprotokolle; die Werte werden nur angezeigt.
- `DisableSensorService` verbietet, den Sensordienst einzurichten.
- `DisableStatusSharing` verhindert, dass dieser Computer seinen Zustand in die Cloud schreibt.

## Sync mit der MatCloud

Die MatCloud ist die selbst betriebene Cloud der Thix-Apps. ThixSense nutzt ihre allgemeine Synchronisierung (App `sense`).

**Verbinden:** Einstellungen › Cloud – die Adresse eintragen und im Browser anmelden (ThixSense zeigt einen Code, du bestätigst ihn auf der Seite
der Cloud) oder mit Benutzername und Passwort. Das Passwort wird nie gespeichert, nur ein Geräte-Token (DPAPI unter Windows, Schlüsselbund unter
macOS). Installiert MatLauncher ThixSense, übernimmt ThixSense dessen Anmeldung.

**Was abgeglichen wird:**

- die **Warnungen**;
- die **Protokolle** – Name, Notiz, Computer, Zeiten und Statistik je Sensor; ihre Werte reisen gepackt mit, solange sie höchstens 1,3 MB groß
  sind und der ganze Eintrag in ein Element der Cloud passt (2 000 000 Zeichen) – sonst steht dort „nur auf &lt;Computer&gt;“;
- der **Zustand jedes Computers** – woraus er besteht, die wichtigsten Werte, zuletzt gesehen, die Version von ThixSense; alle 1, 5 oder
  15 Minuten oder nie (Einstellungen › Cloud › „Status teilen“, Standard 5 Minuten);
- die **Sensor-Einstellungen jedes Computers** – eigene Namen, Favoriten, ausgeblendete Sensoren, die Sensoren im Infobereich und was die
  Kompaktansicht zeigt.

Die zuletzt gemachte Änderung gewinnt, Gelöschtes verschwindet überall. Den Zustand und die Sensor-Einstellungen eines Computers schreibt nur er
selbst. **Nie ein Pfad:** die CSV-Dateien der Protokolle bleiben auf dem Gerät, ebenso der Verlauf der Werte.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/ThixSense.Core` | Modelle (Sensoren, Systemübersicht, Entitäten), Sensorquellen (`Sensors/Windows`: LibreHardwareMonitor, eigene Leser, Sensordienst mit Pipe; `Sensors/Mac`: SMC, IOHID, IOReport, Mach …; der Demo-Computer), Systemübersicht (`SystemInfo`: Windows ohne WMI, macOS mit sysctl und system_profiler), Business-Layer (statische Klassen: `SensorHub`, `SensorFormat`, `AlertService`, `LogService`, `ComputerService`, `SensorPreferenceService`, `SystemInfoService`, `SensorServiceManager`, `ElevationService`, `SyncService` …), `SenseStore` mit SQLite. Die öffentliche Schnittstelle steht in [docs/API.md](docs/API.md). |
| `src/ThixSense.Core/MatCloud` | Kopie des Vertrags von MatCloud. Wird hier nie bearbeitet. |
| `src/ThixSense` | Avalonia-App mit MatDesktop: Hauptfenster, Seiten, Steuerelemente (Sensortabelle, Tabellen, Werkzeugleiste, Kacheln, Diagramme), Kompaktansicht, Tray mit Wertesymbolen, Setup, Selbsttest, Snapshots |
| `src/ThixSense/MatDesktop` | Kopie des Desktop-Toolkits aus MatDesign. Wird hier nie bearbeitet. |
| `tests/ThixSense.Tests` | Sensor-Hub und Demo-Computer, Formatierung, Warnungen, Protokolle, Speicher, Sync zweier Computer, die Windows-Sensoren und der Sensordienst ohne Installation, die reinen Teile der macOS-Quelle, Oberfläche headless, Setup und Updates – ohne echte Sensoren (bis auf einen Test unter macOS) |
| `branding/`, `tools/` | Logo in allen Detailstufen und das Skript, das daraus PNG, ICO und ICNS macht |

Das Design steht in [docs/DESIGN.md](docs/DESIGN.md); was auf einem echten Mac zu prüfen ist, in [docs/MACOS-CHECKS.md](docs/MACOS-CHECKS.md).

## Bauen

```bash
dotnet build ThixSense.slnx
dotnet test tests/ThixSense.Tests
dotnet run --project src/ThixSense -- --demo
```

- Die Tests (gut 230) dauern etwa 4 Minuten. Sie installieren nichts, starten kein Programm und lesen keine echten Sensoren – bis auf einen
  Test, der unter macOS die echte Quelle einmal abfragt.
- Eine eigene Instanz mit eigenen Daten bekommst du mit `THIXSENSE_DATA_DIR=<ordner>`.
- Windows-Build wie in der CI: `dotnet publish src/ThixSense -c Release -r win-x64 -o publish`. Danach prüft sich das Programm mit
  `publish\ThixSense.exe --self-test bericht.txt` selbst; `publish\ThixSense.exe --sensors-report sensoren.txt` schreibt auf, was es an Sensoren
  dieses Computers findet, samt Systembericht.
- Den Sensordienst zum Entwickeln ohne Installation: `ThixSense.exe --sensor-service --console`, dazu
  `ThixSense.exe --sensors-report sensoren.txt --service-pid <Prozess-ID>`.
- Die Bilder für README und Doku: `dotnet run --project src/ThixSense -- --snapshot docs/images` (der Demo-Computer, 30.11.2026 14:32,
  Version 1.0.0; die Bilder des Setups nur unter Windows).

## Versionierung

| Kanal | Branch | Format | Beispiel |
|---|---|---|---|
| Release | `main` | `<major>.<minor>.<build>-<builddate>` | `0.1.42-20261202` |
| Nightly | `dev` | `nightly-<build>-<builddate>` | `nightly-42-20261202` |
| Local | alles andere | `local-<builddate>` | `local-20261202` |

`major.minor` steht in `Directory.Build.props`. Die Build-Nummer ist die Laufnummer der GitHub-Action `desktop`. Der Update-Check vergleicht sie.

## Lizenzen

- **LibreHardwareMonitorLib** 0.9.6 ([LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), Mozilla Public
  License 2.0) – unverändert als NuGet-Paket eingebunden, nur im Windows-Build.
- **PawnIO** 2.2.0 ([namazso/PawnIO](https://github.com/namazso/PawnIO), Treiber unter GPL-2.0) – nicht im Paket von ThixSense: das Setup
  `PawnIO_setup.exe` wird erst beim Einrichten des Sensordienstes aus dem offiziellen Release
  ([namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0)) geladen, geprüft und mit seinem eigenen Installer
  eingerichtet bzw. entfernt.
- Die Namen der SMC-Schlüssel unter macOS folgen [exelban/stats](https://github.com/exelban/stats) (MIT) und VirtualSMC (acidanthera).

## Hinweise

- macOS: Das DMG ist nur ad-hoc signiert, denn es gibt kein Apple-Developer-Konto. Beim ersten Start mit Rechtsklick auf die App „Öffnen“ wählen.
- macOS: Die Sensoren und die Systemübersicht sind unter Windows geschrieben und getestet; auf echten Macs sind sie noch nicht geprüft
  ([docs/MACOS-CHECKS.md](docs/MACOS-CHECKS.md)).
- Windows: Setup und Exe sind nicht signiert. SmartScreen kann beim ersten Start nachfragen.
- ThixSense selbst läuft nie mit Administratorrechten. Nur das Einrichten, Aktualisieren und Entfernen des Sensordienstes fragt einmal nach.
