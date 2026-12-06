# ThixSense – what to check on a real Mac

The macOS source (`src/ThixSense.Core/Sensors/Mac`) and the summary (`src/ThixSense.Core/SystemInfo/MacSystemInfo.cs`, `SystemInfo/Mac`) were
written and tested on Windows: the pure parts run in `MacTests` everywhere, CI runs one test against the real source in its macOS VM (Intel,
no sensors there). **No native macOS call has run on real hardware yet.** These checks need a Mac – ideally an M1, an M3/M4 and an Intel
MacBook, one desktop (Mac mini / Studio / iMac).

Where to look: the app's log `~/Library/Application Support/ThixSense/logs/thixsense-<date>.log`. At every discovery the source writes a line
"macOS sensors: <chip> (<family> <tier>), <model>, macOS <version> – <n> sensors (mach …, smc …, hid …, ioreport …, gpu …, disk …, net …,
battery …), status …", the SMC writes how many keys it has, how many it kept and how long that took, and after its second tick how long one
tick of the kept keys took. A failing area writes "macOS sensors: <area> failed (n×): …".

Compare against: the app **Stats** (exelban/stats) or **iStat Menus** (temperatures, fans), `sudo powermetrics --samplers cpu_power,gpu_power
-i 1000 -n 5` (power, clocks), **Activity Monitor** (load, memory), `netstat -ib` and `iostat -d 1` (network, disks), **System Information**
(the summary, battery).

## 1. SMC
- The source opens `AppleSMCKeysEndpoint` on M1–M4 and `AppleSMC` on Intel: the log shows the key count (Apple Silicon about 1,500–3,000,
  Intel 300–900). The status is "Full" (not "Kein Zugriff auf den SMC").
- Enumeration time (once per start) and **one tick of the kept keys: the budget is 20 ms** at a 1 s interval. Above that the log says that the
  unnamed keys are read only every fifth tick from then on.
- The names on the page "Sensoren" against Stats/iStat: P-/E-cores per generation (`SmcKeyCatalog`: M1, M2, M3, M4 tables; M5/M6 show
  "SMC Tp0K" names), "CPU (heißester Kern)" ≈ the hottest core in Stats, fans (Apple Silicon fans at rest read 0 RPM), "System gesamt"
  (PSTR). On a Mac Studio / mini: is PSTR 0? Then the system power role must be on PDTR (or PD0R).
- No implausible values (−127 °C, 0 °C, thousands of watts) and no constant ≈ 51.8 °C sensor (TR0Z / "PMU tcal" are left out).

## 2. IOHID (Apple Silicon)
- `hid/...` names on M1 versus M3/M4 (M2 and later may lack the "MTR" names) – do they land in the right group (CPU / P- and E-cluster, GPU,
  SSD, battery, board)?
- Do raw `PMU tdev` values appear (above 130 → shown ÷ 256)? Are there duplicate names (" #2")?
- Leave the app running across a sleep: after waking the IOHID values come back (the client is renewed after a gap of more than 30 s).
- CPU load of ThixSense itself in Activity Monitor stays low (stats #3485 burned 76 % of a core by recreating the client).

## 3. IOReport (Apple Silicon)
- "CPU-Leistung", "GPU-Leistung", "Neural Engine", "DRAM-Leistung" against `sudo powermetrics --samplers cpu_power,gpu_power -i 1000 -n 5`
  on macOS 15/26 (within a few percent under load).
- **macOS 27**: does the CPU power stay away under load instead of showing 0 W, and does the status get the hint "macOS 27 gibt die
  CPU-Leistung nicht mehr frei"? No spike of hundreds of watts after a quiet period. GPU power keeps working.
- Cluster clocks "P-Cluster" / "E-Cluster" against powermetrics' "active frequency"; the GPU clock on an M4 (the DVFS tables are in kHz
  there: values must be around 300–1,600 MHz, not 1,000 times off).
- M5 / M6 if available: are there "M-Cluster" values, and are they plausible?

## 4. Rosetta
- Run the **osx-x64** build on an Apple Silicon Mac: the status is "Limited" with the hint "Die Apple-Silicon-Version installieren"; the
  processor is named by its real chip (the source asks `arch -arm64 sysctl`). Compare the sensor counts per area in the log with the arm64
  build (do SMC, IOHID and IOReport work under Rosetta at all?).

## 5. Network, memory, disks
- Download/upload of the primary interface against `netstat -ib` (byte counters, two readings a second apart): within about 1 %. The
  interface names ("WLAN (en0)") appear about 10 s after the start; with a USB/Thunderbolt Ethernet adapter plugged in, the roles move to
  the interface macOS routes through.
- Memory "Belegt", "App-Speicher", "Reserviert", "Komprimiert", "Zwischengespeicherte Dateien", "Speicherdruck" against Activity Monitor.
- Disk read/write/activity against `iostat -d 1`; mounting a dmg must not add a disk image as a drive; plugging in a USB disk adds it (the hub
  discovers again) and unplugging removes it.

## 6. Battery
- Charge, wear, cycles against System Information › Power on an **Apple Silicon MacBook** (CurrentCapacity is percent) and an **Intel
  MacBook** (mAh). "Entladeleistung" on battery, "Ladeleistung" on the charger, "Restlaufzeit" only on battery.
- A desktop (Mac Studio / mini on macOS 27.2 publishes the battery service with `BatteryInstalled = No`): no battery hardware at all.

## 7. System summary (page "System")
- How long the first opening of the page takes (system_profiler: about 1–5 s on M1/M4/Intel; 45 s timeout).
- Chip, P/E cores, memory, GPU cores, the built-in display ("Liquid Retina XDR", physical pixels, 120 Hz), external screens, NVMe/SATA
  drives (an Intel iMac with Fusion Drive shows both halves), network services, battery health/cycles, macOS version/build, "MacBook Pro
  (Mac15,6)". On macOS 27: the `number_processors` text is not used (cores come from sysctl) – are the P/E counts right? Intel: the memory
  slots with maker and part number.
- "Bericht kopieren": no serial number, no UUID, no MAC or IP address in the text.

## 8. CI (`macos-15-intel`, a VM)
- `MacTests.The_macos_source_discovers_and_polls_this_mac_without_throwing` runs there: Discover and two Polls must not throw, the status is
  Limited ("Virtuelle Maschine") with Mach, network and disk sensors. The test writes the status and the sensor count per area to its output
  (`dotnet test --filter The_macos_source --logger "console;verbosity=detailed"`): a count for `smc` tells that the VM has a (virtual) SMC.
- The same test on the owner's Mac (`dotnet test tests/ThixSense.Tests --filter The_macos_source --logger "console;verbosity=detailed"`) is a
  quick first look before the app: Full, and sensor counts for smc, hid, ioreport, gpu, disk, net (and battery on a MacBook).

## 9. Dock and menu bar ("Anwendung ins Tray minimieren")
- On (the default): started at sign-in ThixSense is only in the menu bar; opening the window puts it in the Dock, Cmd+W / the red button takes
  it out of the Dock again (NSApplication activation policy through objc, `TrayBehavior.MacDock`), the menu bar icon and the value icons stay.
- Off (Einstellungen › Allgemein): no icon in the menu bar (also no value icons), closing the window ends ThixSense (a running log gets its
  end), an ordinary app in the Dock – also after the next start.
