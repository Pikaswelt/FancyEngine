---
description: FancyEngine Windows-Desktop-OS steuern, einrichten, sehen (Screenshots), Apps verteilen, Popups zeigen, Widgets/Wallpaper/RGB/Audio/Task-Manager verwalten.
---

Nutze den **FancyEngine MCP-Server** (`fancyengine_*` Werkzeuge) und den Skill `fancyengine`, um den Wunsch des Nutzers direkt auf seinem Windows-Desktop umzusetzen.

Anfrage des Nutzers: $ARGUMENTS

Vorgehen:
1. Rufe zuerst `fancyengine_overview` auf (und bei Optik/Layout zusätzlich `fancyengine_screenshot`).
2. Wenn noch nichts eingerichtet ist oder keine konkrete Anfrage mitgegeben wurde, biete über `fancyengine_ask` oder `fancyengine_form` eine interaktive 1-Klick-Einrichtung an (Design/Preset, Widgets, Dock-Apps, Wallpaper & Zeitpläne, FUN68-Tastatur- & PC-RGB, Custom Task-Manager).
3. Führe gewünschte Änderungen direkt über die `fancyengine_*` Tools aus (Desktop konfigurieren, Apps starten & per `fancyengine_arrange_windows` verteilen, Wallpaper-Zeitpläne, RGB/Audio/Widgets setzen).
4. Kontrolliere visuelle Änderungen per `fancyengine_screenshot` und zeige zum Abschluss ein kurzes `fancyengine_popup` (`kind: "success"`).
