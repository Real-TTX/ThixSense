<p align="center"><img src="branding/png/thixsense-full.png" alt="ThixSense" width="420"></p>

# ThixSense

Der Hardware-Monitor für Windows und macOS (C#, Avalonia mit MatDesktop) – eine Alternative zu HWiNFO: jeder Sensor deines Computers mit
**Aktuell, Minimum, Maximum und Durchschnitt**, eine Systemübersicht, eine Kompaktansicht, Werte im Infobereich, Protokolle und Warnungen – und mit
der ThixCloud alle deine Computer an einem Ort.

> **Stand:** Das Gerüst steht – Fenster, Setup, Updates, Autostart, Infobereich, Sync, Einstellungen, der Sensor-Hub mit Statistik und Verlauf,
> Protokolle, Warnungen, Geräte und Sensor-Einstellungen im Business-Layer, der Demo-Computer. **In Arbeit** sind die Seiten (sie zeigen noch
> „In Arbeit“), die Kompaktansicht, die Werte im Infobereich und die echten Sensorquellen für Windows und macOS. Bis dahin zeigt
> `ThixSense --demo` einen simulierten Beispielrechner.

![Übersicht](docs/images/main-overview-light.png)

## Was ThixSense kann

- **Sensoren** (in Arbeit): Temperaturen, Takt, Last, Leistung, Spannungen, Ströme, Lüfter, Laufwerke, Netzwerk und Akku – gruppiert nach Hardware,
  mit Suche, Filtern (Hardware, Art, nur Favoriten, ausgeblendete), Sortierung, Sparkline je Sensor und „Statistik zurücksetzen“. Ein Sensor öffnet
  sein Diagramm, seine Einstellungen (eigener Name, Favorit, im Infobereich, ausgeblendet) und eine Warnung für ihn.
- **Übersicht** (in Arbeit): Kacheln für Prozessor, Grafikkarte, Arbeitsspeicher, Laufwerke, Netzwerk und Akku mit Verlauf, darunter die Favoriten.
- **System** (in Arbeit): woraus der Computer besteht – Prozessor (Kerne, Threads, Takt, Caches, Sockel, Befehlssätze), Grafik, Speicher und
  Module, Mainboard und BIOS, Laufwerke, Bildschirme, Netzwerk, Betriebssystem, Akku –, als Bericht zum Kopieren oder Speichern.
- **Kompaktansicht** (in Arbeit): ein kleines Fenster immer im Vordergrund mit deinen Favoriten, Wert und Sparkline; Größe, Deckkraft und Grafiken
  einstellbar, merkt sich seine Position.
- **Infobereich / Menüleiste** (in Arbeit): bis zu vier Werte im Menü des Symbols oder als eigene kleine Symbole.
- **Protokolle:** die Werte der gewählten Sensoren in einem eigenen Intervall als CSV (`;`, Dezimalkomma wählbar, UTF-8) – mit Statistik je Sensor,
  Größenlimit, Start mit ThixSense auf Wunsch, Export. Kleine Protokolle reisen mit ihren Werten durch die Cloud, sodass jeder deiner Computer ihr
  Diagramm zeigen kann (die Seite dazu ist in Arbeit).
- **Warnungen:** eine Regel je Sensor oder Rolle („CPU-Temperatur über 90 °C für 10 s“) – auf diesem oder jedem Computer –, mit Mitteilung,
  Pause bis zur nächsten Meldung und auf Wunsch einem Protokoll, das startet (die Seite dazu ist in Arbeit).
- **Geräte:** jeder Computer deines Kontos schreibt alle paar Minuten seinen Zustand – System, Temperaturen, Last, zuletzt gesehen – in die Cloud
  (die Seite dazu ist in Arbeit).
- **°C oder °F**, deutsche Zahlen („4.812 MHz“, „65,3 W“, „12,4 MB/s“).

## Sensorquellen

| System | Quelle | Stand |
|---|---|---|
| Windows | LibreHardwareMonitor im Programm (Last, GPU, Speicher, Netzwerk, Akku); Temperaturen, Spannungen, Lüfter und SMART über den **Sensordienst** (Windows-Dienst mit dem PawnIO-Treiber, eingerichtet mit einer Rückfrage der Benutzerkontensteuerung) | in Arbeit |
| macOS | IOKit (SMC, HID-Temperaturen), IOReport (Leistung, Takt), Mach (Last, Speicher), Netzwerk, Akku, Laufwerke – ohne Administratorrechte | in Arbeit |
| Demo | `ThixSense --demo` oder `THIXSENSE_DEMO=1`: der Beispielrechner „ANNA-PC“ (AMD Ryzen 9 7950X, NVIDIA GeForce RTX 4080, ASUS ROG STRIX X670E-E mit Nuvoton NCT6799D, 64 GB DDR5, zwei NVMe, 2,5-GbE) – simuliert, ruhig schwankende Werte; außerdem ein MacBook Pro mit M3 Pro und Akku für Tests und Bilder | fertig |

## Installation

Fertige Builds liegen unter [Releases](https://github.com/Real-TTX/ThixSense/releases):

- **Windows:** `ThixSenseSetup.exe` installiert ThixSense ohne Administratorrechte für dein Benutzerkonto nach `%LocalAppData%\Programs\ThixSense`. Die Exe ist zugleich ihr eigenes Setup: Starten installiert oder aktualisiert, „Installierte Apps“ deinstalliert.
- **macOS:** `ThixSense-macOS-arm64.dmg` (Apple Silicon) oder `ThixSense-macOS-x64.dmg` (Intel) öffnen und ThixSense in „Programme“ ziehen.

Das Setup bietet einen Autostart bei der Anmeldung an. ThixSense startet dann im Infobereich beziehungsweise in der Menüleiste (Einstellung „Im
Infobereich starten“) und liest die Sensoren für Protokolle und Warnungen. Das Fenster zu schließen versteckt es nur; ganz beenden geht über
„Beenden“ im Symbol – ein laufendes Protokoll wird dabei sauber abgeschlossen.

Ohne Fenster (für Skripte, Intune und Ähnliches):

| Befehl | Wirkung |
|---|---|
| `ThixSenseSetup.exe --quiet` | installiert mit den Standardoptionen |
| `ThixSenseSetup.exe --update` | installiert oder aktualisiert still |
| `ThixSense.exe --uninstall [--quiet]` | deinstalliert; Warnungen, Protokolle und Einstellungen bleiben, wenn du nichts anderes wählst |

### Updates (OTA)

Jeder Kanal hat ein mitlaufendes Release: `release-channel` für den Branch `main` und `nightly-channel` für `dev`. Darin liegt
`thixsense-update.json` mit Version, Build-Nummer und SHA-256 jedes Pakets.

ThixSense prüft kurz nach dem Start und danach alle 6 Stunden. Es lädt eine neue Version im Hintergrund und prüft die Prüfsumme.
Mit „Updates automatisch installieren“ (Full-Auto-Update, Standard) installiert ThixSense ohne Rückfrage – nie, während du das Fenster benutzt; ein
laufendes Protokoll wird vorher sauber beendet. Unter Einstellungen › Updates geht es auch von Hand. Lokale Builds aktualisieren sich nie selbst.

Administratoren können per Richtlinie eingreifen. Unter Windows liegt sie in `HKLM\SOFTWARE\Policies\ThixSense` (DWORD 1), unter macOS im
Konfigurationsprofil `info.schmoldt.thixsense`:

- `LockConfiguration` sperrt die Einstellungen.
- `DisableCloud` schaltet die Synchronisierung ab.
- `DisableUpdates` schaltet die Updates ab.
- `DisableLogging` verbietet Sensorprotokolle.
- `DisableSensorService` verbietet, den Sensordienst einzurichten.
- `DisableStatusSharing` verhindert, dass dieser Computer seinen Zustand in die Cloud schreibt.

## Sync mit der ThixCloud

Die ThixCloud (MatCloud) ist die selbst betriebene Cloud der Thix-Apps. ThixSense nutzt ihre allgemeine Synchronisierung (App `sense`).

**Verbinden:** Einstellungen › Cloud – die Adresse eintragen und im Browser anmelden (ThixSense zeigt einen Code, du bestätigst ihn auf der Seite
der Cloud) oder mit Benutzername und Passwort. Das Passwort wird nie gespeichert, nur ein Geräte-Token (DPAPI unter Windows, Schlüsselbund unter
macOS). Installiert ThixLauncher ThixSense, übernimmt ThixSense dessen Anmeldung.

**Was abgeglichen wird:** die Warnungen, die Protokolle (mit ihren Werten, wenn sie gepackt höchstens 1,5 MB groß sind – sonst „nur auf
&lt;Computer&gt;“), der Zustand jedes Computers (System, Werte der Rollen, zuletzt gesehen; alle 1, 5 oder 15 Minuten oder nie) und die
Sensor-Einstellungen jedes Computers. Die zuletzt gemachte Änderung gewinnt, Gelöschtes verschwindet überall. **Pfade dieses Computers** (die
CSV-Dateien) bleiben auf dem Gerät; der Verlauf der Werte wird nie abgeglichen.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/ThixSense.Core` | Modelle (Sensoren, Systemübersicht, Entitäten), Sensorquellen (`ISensorSource`, `DemoSensorSource`), Business-Layer (statische Klassen: `SensorHub`, `SensorFormat`, `AlertService`, `LogService`, `ComputerService`, `SensorPreferenceService`, `SystemInfoService`, `SensorServiceManager`, `ElevationService`, `SyncService` …), `SenseStore` mit SQLite. Die öffentliche Schnittstelle steht in [docs/API.md](docs/API.md). |
| `src/ThixSense.Core/MatCloud` | Kopie des Vertrags von MatCloud. Wird hier nie bearbeitet. |
| `src/ThixSense` | Avalonia-App mit MatDesktop: Hauptfenster, Seiten, Steuerelemente (Tabellen, Werkzeugleiste, Kacheln, Diagramme), Setup, Tray, Selbsttest, Snapshots |
| `src/ThixSense/MatDesktop` | Kopie des Desktop-Toolkits aus MatDesign. Wird hier nie bearbeitet. |
| `tests/ThixSense.Tests` | Sensor-Hub und Demo-Computer, Formatierung, Warnungen, Protokolle, Speicher, Sync zweier Computer, Oberfläche headless, Setup und Updates – nie mit echten Sensoren |
| `branding/`, `tools/` | Logo in allen Detailstufen und das Skript, das daraus PNG, ICO und ICNS macht |

Das Design steht in [docs/DESIGN.md](docs/DESIGN.md).

## Bauen

```bash
dotnet build ThixSense.slnx
dotnet test tests/ThixSense.Tests
dotnet run --project src/ThixSense -- --demo
```

- Eine eigene Instanz mit eigenen Daten bekommst du mit `THIXSENSE_DATA_DIR=<ordner>`.
- Windows-Build wie in der CI: `dotnet publish src/ThixSense -c Release -r win-x64 -o publish`. Danach prüft sich das Programm mit `publish\ThixSense.exe --self-test bericht.txt` selbst.
- Die Bilder für README und Doku: `dotnet run --project src/ThixSense -- --snapshot docs/images` (der Demo-Computer, 30.11.2026 14:32, Version 1.0.0).

## Versionierung

| Kanal | Branch | Format | Beispiel |
|---|---|---|---|
| Release | `main` | `<major>.<minor>.<build>-<builddate>` | `0.1.42-20261202` |
| Nightly | `dev` | `nightly-<build>-<builddate>` | `nightly-42-20261202` |
| Local | alles andere | `local-<builddate>` | `local-20261202` |

`major.minor` steht in `Directory.Build.props`. Die Build-Nummer ist die Laufnummer der GitHub-Action `desktop`. Der Update-Check vergleicht sie.

## Hinweise

- macOS: Das DMG ist nur ad-hoc signiert, denn es gibt kein Apple-Developer-Konto. Beim ersten Start mit Rechtsklick auf die App „Öffnen“ wählen.
- Windows: Setup und Exe sind nicht signiert. SmartScreen kann beim ersten Start nachfragen.
- ThixSense selbst läuft nie mit Administratorrechten. Nur der Sensordienst unter Windows braucht sie (einmal beim Einrichten); er liegt in
  `%ProgramFiles%\ThixSense\Sensordienst`, wo nur Administratoren schreiben dürfen.
