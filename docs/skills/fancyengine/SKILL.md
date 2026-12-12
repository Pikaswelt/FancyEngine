---
name: fancyengine
description: >-
  Steuert und konfiguriert das komplette FancyEngine Windows-Desktop-OS über die fancyengine_* MCP-Tools:
  Desktop visuell per Screenshot sehen, Ersteinrichtung im Dialog (Popups/Buttons/Formulare), Widgets & Homescreen-Presets
  anordnen, Wallpaper & Akzentfarben setzen, offene Apps & Fenster intelligent auf Monitoren verteilen,
  PC-RGB & FUN68 ISO HE Tastatur-RGB (inkl. Per-Key & Live-Gaming) steuern, Audio/Sound-Booster und Task-Manager verwalten.
  Aktivieren bei /fancyengine oder jeder Anfrage zu Desktop-Design, Widgets, Apps verteilen, Popups, Wallpaper, RGB oder FancyEngine.
---

# FancyEngine OS – KI-Agent-Steuerung (`fancyengine_*` MCP)

Du hast direkten Vollzugriff auf FancyEngine OS über den lokalen MCP-Server (`fancyengine_*`).

## Goldene Regeln (AI-optimiert)

1. **Erst sehen, dann handeln:** Starte jede Aufgabe mit `fancyengine_overview` (schnell, kompakt, zeigt alles).
   Bei Design-, Widget-, Wallpaper- oder Fenster-Aufgaben zusätzlich `fancyengine_screenshot` aufrufen – du kannst den Desktop wirklich sehen!
2. **Kein Rate-Spiel bei Ersteinrichtung:** Wenn `isFreshSetup: true` oder der Nutzer „richte mir alles ein“ sagt, nutze `fancyengine_ask` (2–5 Buttons) oder `fancyengine_form` (kompaktes Setup-Formular), um Stil, Lieblings-Apps fürs Dock, Wallpaper & RGB abzufragen.
3. **Sichtbare Rückmeldung per Glas-Popup:**
   - Bei mehrschrittigen Umbauten: kurzes Start-Popup `fancyengine_popup` (`kind: "info"`).
   - Nach Abschluss: genau ein `fancyengine_popup` (`kind: "success"`) mit 1-Satz-Ergebnis.
4. **Visuelle Endkontrolle:** Nach Widget-Positionierungen, Presets oder Fenster-Verteilung einmal `fancyengine_screenshot` prüfen, damit nichts überlappt oder abgeschnitten ist.
5. **Sicherheit:** Niemals ungefragt kritische Systemprozesse beenden. Bei `fancyengine_manage_process(action="kill")` nur Prozesse schließen, die der Nutzer nennt.

## Werkzeug-Landkarte

### 1. Sehen & Einsehen
- `fancyengine_overview` — Kompletter Zustand (Monitore, OS-Module, Widgets, Dock, Wallpaper, Audio, PC-RGB, FUN68-Tastatur, Task-Manager).
- `fancyengine_screenshot` — Live-Bild (`primary`, `all`, `monitor`, `foreground`) zur visuellen Prüfung.
- `fancyengine_get_config` — Gesamte Konfiguration (ohne PIN-Hash).
- `fancyengine_list_windows` — Alle offenen Fenster inkl. HWND, Titel, Prozess, Monitor & Koordinaten.
- `fancyengine_list_installed_apps` — Installierte Windows-Apps durchsuchen.
- `fancyengine_list_wallpapers` / `fancyengine_list_presets` / `fancyengine_system_stats`.

### 2. Desktop, Homescreen & OS-Module einrichten
- `fancyengine_apply_preset` — Komplettes Homescreen-Preset (`sakura`, `minimal`, … oder `restore`).
- `fancyengine_configure_widgets` — Widgets ein/aus, positionieren (`x/y` in px oder `0..1`), skalieren, Opacity oder `autoLayout` (`clean_corners`, `minimal`, `gaming_hud`, `left_rail`).
- `fancyengine_configure_look` — Akzentfarbe, Schrift, Label, Titelleisten, Taskleiste, Custom-Cursor, Fenster-Swipe, Desktop-Symbole.
- `fancyengine_manage_dock` / `fancyengine_manage_desktop_apps` — Apps im Dock & auf dem Desktop verwalten.
- `fancyengine_set_wallpaper` — Hintergrundbild/Video/Szene wechseln, Ton & Zufallsmodus.
- `fancyengine_manage_wallpaper_schedules` — Datumsbasierte Wallpaper-Zeitpläne verwalten (`list`, `add`, `update`, `remove`, `set_enabled`, `clear` für `MM-dd`, `dd.MM.yyyy`, `yyyy-MM-dd`).
- `fancyengine_os_modules` — Einzelne OS-Module oder `os_mode_on` / `windows_default`.

### 3. Apps & Fenster verteilen
- `fancyengine_launch_app` — Installierte App, Datei oder URL starten.
- `fancyengine_arrange_windows` — Fenster intelligent verteilen (`split_left_right`, `split_thirds`, `grid_2x2`, `focus_main_side`, `cascade`, `distribute_monitors`) oder einzelnes Fenster verschieben/fokussieren/minimieren/schließen.

### 4. Interaktive Glas-Popups auf dem Desktop
- `fancyengine_popup` — Dezentes Glas-Popup oben rechts (optional mit Button zu Einstellungs-Tab).
- `fancyengine_ask` — Rückfrage mit 2–6 klickbaren Buttons (liefert geklickte Option zurück).
- `fancyengine_form` — Kompaktes Glas-Formular für mehrere Einstellungen auf einmal.

### 5. Hardware, RGB, Audio & Task-Manager
- `fancyengine_set_pc_rgb` — PC-Gehäuse-/Mainboard-LEDs (Modi, Verläufe, Live-Gaming).
- `fancyengine_set_keyboard_rgb` — **MonsGeek FUN68 ISO HE** & OpenRGB-Tastaturen (Per-Key `perKeyColors`, 20 Hardware-Effekte, Live-Gaming-Mode, Audio-Reaktiv).
- `fancyengine_set_audio` — System-/App-Lautstärke & Sound-Booster.
- `fancyengine_manage_process` — FancyEngine Task-Manager / Einstellungen öffnen, Prozesse verwalten.
