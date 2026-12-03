# ThixSense – Logo

Ein Prozessor-Chip, auf dessen Kern ein Messwert lebt: eine Pulslinie, die warm beginnt und heiß endet – ThixSense misst, was die Hardware
gerade tut. Warme Kachel von Koralle zum Rosenrot des Akzents, ein silberner Chip mit drei Pins je Seite, den ein weicher Schatten von der
Kachel hebt, der Kern in Graphit in einer eingelassenen Fassung mit feinem Messraster, der Puls im Verlauf von Bernstein zu Rose mit einem
Glühen. Kein Text im Icon; die Wortmarke steht nur im vollen Logo.

| Farbe | Wert | Einsatz | Kontrast |
|---|---|---|---|
| Akzent | **#E11D48** (Rose 600) | App-Akzent, „Sense“ in der Wortmarke | weißer Text darauf 4,7 : 1; auf Weiß 4,7 : 1 |
| Kachel-Verlauf | **#FF8A5B → #E11D48** | Kachel (Icon, Wolke, volles Logo) | Chip-Deckel unten (#D7DCE6) auf dem Rosenrot 3,4 : 1 |
| Kleine Kachel | **#EF3F52** | Kachel von `logo-small` (16–32 px) | Rahmen und Pins weiß 3,8 : 1, Kern 4,1 : 1 |
| Chip | **#FFFFFF → #D7DCE6** (Pins #FFFFFF → #E1E5EC) | Deckel und Pins | – |
| Fassung | **#A9B2C1 → #F7F8FA** | die eingelassene Kante um den Kern | – |
| Kern (Graphit) | **#2E3547 → #161B26** (klein #1E2433) | der Kern des Chips, darauf das Raster in Weiß 6 % | Puls weiß darauf 15,5 : 1 |
| Puls | **#FFD27A → #FF4D6D** (Glühen #FF4D6D 30 %; klein weiß) | die Messkurve | Bernstein auf Graphit 8,6 : 1, Rose 5,4 : 1 |
| Schatten | **#9F1239** 45 % | unter Chip und Pins | – |
| Wolke | **#881337** (Rose 900, weißer Rand) | Wolken-Abzeichen von `logo-cloud` | weißer Rand 9,6 : 1 |
| Tinte | **#111827** | „Thix“ in der Wortmarke | auf Weiß 17,7 : 1 |

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `logo-icon.svg` | voll (ab 40 px): silberner Chip mit drei Pins je Seite und Schatten, Fassung, Graphit-Kern mit Messraster, Puls mit Verlauf und Glühen, Kachel mit Rand | App-Icon (Windows-.ico ab 40 px, macOS-.icns), Fenster, Über-Seite, Setup |
| `logo-small.svg` | reduziert (16–32 px): Kachel randlos in einer Farbe, Pins und Rahmen weiß, Kern Graphit, großer weißer Puls; kein Schatten, kein Raster, kein Glühen; Pins, Rahmen und Kern auf dem 32-px-Raster (Vielfache von 8) | Favicon, kleine .ico-Größen, Taskleiste, Windows-Infobereich (`tray-windows.ico`, `logo-64.png`) |
| `logo-tray.svg` | einfarbig, ohne Kachel: der Chip als Kontur mit drei Pins je Seite, der Puls darin – wie ein Symbol des Systems | macOS-Menüleiste (Template-Bild, das System färbt es) |
| `logo-cloud.svg` | voll, randlose Kachel: der Chip etwas kleiner oben links, unten rechts die Wolke | Kachel für Startbildschirme und die MatCloud (auch „maskable“, alles Wichtige im inneren Kreis von 80 %): `png/thixsense-cloud-*.png` |
| `logo-full.svg` | Icon und Wortmarke „Thix**Sense**“ (für helle Flächen) | README, Kopfzeilen, Über-Seiten |

Der Infobereich von Windows zeigt die kleine Kachel: Sie hebt sich in Rosenrot von hellen und dunklen Taskleisten ab. MatTray schneidet
unten rechts den Punkt des Zustands hinein; Chip und Anstieg des Pulses bleiben sichtbar. Die macOS-Menüleiste bekommt das einfarbige
Template-Bild; das System färbt es hell oder dunkel.

`png/` enthält alle gerenderten Größen. Nach jeder Änderung an einer SVG neu erzeugen:

```
cd tools && npm install && node render-icons.js
```

Das Skript rendert mit Playwrights Headless-Chromium (`%LOCALAPPDATA%\ms-playwright\chromium_headless_shell-*`, zu installieren mit
`npx playwright install chromium-headless-shell`). Microsoft Edge startet es unter Windows nie: Edge prüft beim Start mit einem frischen Profil,
ob das Windows-Konto ein leeres Kennwort hat, und das zählt als fehlgeschlagene Anmeldung. Fehlt die Headless-Shell, bricht das Skript mit
einem Hinweis ab. Es schreibt zusätzlich `src/ThixSense/Assets/*`:

| Datei | Inhalt |
|---|---|
| `thixsense.ico` | Programm- und Fenster-Icon: 16–32 px aus `logo-small`, 40–256 px aus `logo-icon` |
| `tray-windows.ico` | die kleine Kachel in 16, 20, 24, 32 px |
| `tray-macos.png` | das Template-Bild der Menüleiste, 44 px (22 pt @2x) |
| `logo-256.png` | das Logo im Fenster (Titelleiste, Setup, Über-Seite) |
| `logo-64.png` | das Zeichen des Windows-Infobereichs (`logo-small` in 64 px; MatTray setzt den Zustandspunkt hinein) |

Die macOS-Varianten `png/thixsense-mac-*.png` lassen den Rand frei, den Apple um die Kachel verlangt; `scripts/package-macos.sh` baut
daraus das `.icns`. Das Logo liegt außerdem in der MatCloud unter `src/MatCloud/wwwroot/img/apps/thixsense*`: `thixsense.svg`
(= `logo-icon.svg`), `thixsense-small.svg` (= `logo-small.svg`), `thixsense-256.png` und `thixsense-512.png` (= `png/thixsense-256.png`,
`png/thixsense-512.png`).
