# NovaShell

Eine eigene, ressourcenschonende Windows-Oberfläche (C# / WPF, .NET 9) – läuft **über** Windows,
ohne Systemdateien zu verändern. Alles lässt sich jederzeit rückgängig machen.

## Funktionen

- **Start-Animation** beim Hochfahren – eingebaute Animation in deiner Akzentfarbe oder ein **eigenes Video** (.mp4/.wmv). Taste oder Klick überspringt.
- **Sperrbildschirm mit PIN** – Uhr, weichgezeichneter Hintergrund, Ziffernblock; Win-Taste, Alt+Tab, Alt+F4 und Strg+Esc sind gesperrt, weitere Monitore werden abgedunkelt. Nach 5 Fehlversuchen gibt es eine Wartezeit.
- **Automatisch sperren** nach Inaktivität, nach dem Standby und/oder beim Start (nicht, während eine App im Vollbild läuft).
- **Dock** am unteren Rand mit angehefteten Apps und Uhr. Es reserviert seinen Platz wie die Taskleiste und blendet sich bei Vollbild-Spielen oder -Videos aus.
- **Eigenes Startmenü** mit Suche über alle installierten Apps (auch Store-Apps) und Energie-Optionen. Per Rechtsklick lassen sich Apps ans Dock heften.
- Optional: Die **Windows-Taste** öffnet das NovaShell-Startmenü. Kombinationen wie Win+E funktionieren weiterhin.
- Akzentfarbe, Name, Hintergrund und alles andere sind in den Einstellungen änderbar, mit Live-Vorschau der Farbe.

| Tastenkürzel | Aktion |
|---|---|
| `Strg+Alt+L` | Sperren |
| `Strg+Alt+Leertaste` | Startmenü |

## Performance

- Läuft nur als **ein** Prozess. Uhren wachen einmal pro Minute auf, nicht jede Sekunde.
- Der Tastatur-Hook ist nur aktiv, solange er gebraucht wird.
- Der Hintergrund-Blur wird **einmal** klein berechnet statt als Live-Effekt.
- Icons werden im Hintergrund geladen und zwischengespeichert.
- Nach Animationen und dem Entsperren gibt NovaShell Arbeitsspeicher ans System zurück.
- Workstation-GC ohne Hintergrund-Thread, Tiered PGO.

## Bauen & Starten

Voraussetzung ist das [.NET 9 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run -c Release
```

Als einzelne, schnell startende EXE veröffentlichen:

```bash
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true -o publish
```

Beim ersten Start öffnen sich die Einstellungen: **PIN festlegen** und optional „Mit Windows starten“ aktivieren.
Start ohne Animation: `NovaShell.exe --no-boot`.

## Wichtig zur Sicherheit

Der NovaShell-Sperrbildschirm ist ein **Komfort-Sperrbildschirm** und ersetzt nicht die Windows-Anmeldung.
`Strg+Alt+Entf` lässt sich technisch nicht blockieren (das ist so gewollt). Für echten Schutz deshalb
weiterhin ein Windows-Passwort oder Windows Hello verwenden.

**PIN vergessen?** `Strg+Alt+Entf` → Task-Manager → NovaShell beenden und anschließend
`%APPDATA%\NovaShell\settings.json` löschen (setzt alles zurück).

Einstellungen und Fehlerprotokoll liegen in `%APPDATA%\NovaShell\`. Den Autostart entfernst du über die Einstellungen
oder unter *Task-Manager → Autostart*.

## Struktur

| Datei | Inhalt |
|---|---|
| `App.xaml(.cs)` | Ablauf, Tray-Icon, Hotkeys, Auto-Sperre, gemeinsame Styles |
| `BootWindow` | Start-Animation / Video |
| `LockWindow` | Sperrbildschirm + Abdeckung weiterer Monitore |
| `DockWindow` | Dock (AppBar) |
| `LauncherWindow` | Startmenü mit Suche |
| `SettingsWindow` | Einstellungen |
| `Config.cs` | Einstellungen (JSON), PIN-Hash (PBKDF2), Autostart |
| `Shell.cs` | Theme, App-Liste, Icons, Hintergrund |
| `KeyboardHook.cs` / `Native.cs` | Win32-Schnittstellen |
