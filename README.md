# NovaShell

Eine eigene, ressourcenschonende Desktop-Oberfläche für Windows (C# / WPF, .NET 9).
Alle Widgets liegen **direkt auf dem Desktop**, also über dem Hintergrundbild und unter allen Fenstern.
Apps und Spiele laufen ganz normal im Vollbild. Systemdateien werden nicht verändert.

## Desktop-Widgets

| Widget | Beschreibung |
|---|---|
| **Label** | Kleiner Schriftzug oben links (z. B. `KANSO / SAKURA NIGHT`) |
| **Uhr** | Wochentag, große dünne Uhrzeit und Datum, oben rechts |
| **Kalender** | Monatsübersicht, der heutige Tag in der Akzentfarbe |
| **Audio-Welle** | Reagiert live auf den Sound deines PCs (WASAPI-Loopback) |
| **Dock** | Deine Apps; beim ersten Start werden die Taskleisten-Apps übernommen |

Jedes Widget lässt sich **ein- und ausschalten, verschieben, skalieren und transparenter machen**.
Zum Verschieben: Einstellungen → **Widgets anordnen** (oder Tray-Menü), dann die Widgets einfach mit der Maus ziehen.

## Außerdem

- **Einstellungen** mit Seitenleiste: Desktop, Dock, Aussehen (Akzentfarbe, Schrift), Sperrbildschirm, Start-Animation, System. Jede Änderung gilt sofort.
- **Start-Animation**: Eine Leuchtlinie wächst zur Welle, dein Name baut sich Buchstabe für Buchstabe auf. Optional läuft stattdessen ein eigenes Video.
- **Sperrbildschirm mit PIN**: Uhr, weichgezeichneter Hintergrund und Ziffernblock. Gesperrt wird beim Start, nach Inaktivität und nach dem Standby.
- **Startmenü** mit Suche über alle Apps (`Strg+Alt+Leertaste`), optional auch über die Windows-Taste.

| Tastenkürzel | Aktion |
|---|---|
| `Strg+Alt+L` | Sperren |
| `Strg+Alt+Leertaste` | Startmenü |

## Performance

- Rein ereignisgesteuert, kein Polling. Im Leerlauf liegt die CPU bei etwa 0,1 %.
- Die Uhren wachen nur einmal pro Minute auf.
- Die Audio-Welle zeichnet nur, solange Ton läuft. Verdeckt ein Fenster den Desktop (maximiert oder Vollbild), stoppt sie mitsamt der Audio-Aufnahme.
- Jedes Widget ist ein kleines eigenes Fenster statt eines großen transparenten Overlays.
- Icons werden zwischengespeichert, der Sperrbildschirm-Blur wird nur einmal berechnet, und nach Animationen gibt NovaShell Arbeitsspeicher frei.

## Bauen & Starten

Voraussetzung ist das [.NET 9 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run -c Release
```

Als einzelne EXE veröffentlichen:

```bash
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true -o publish
```

Startoptionen:

- `--no-boot`: Start ohne Animation.
- `--preview <ordner>`: Zeichnet Widgets, Einstellungsseiten und Start-Animation als PNG (zum Entwickeln).

## Sicherheit

Der Sperrbildschirm ist ein **Komfort-Schutz** und ersetzt nicht die Windows-Anmeldung, denn `Strg+Alt+Entf` lässt sich bewusst nicht blockieren.

**PIN vergessen?** `Strg+Alt+Entf` → Task-Manager → NovaShell beenden und anschließend `%APPDATA%\NovaShell\settings.json` löschen.

## Struktur

| Datei | Inhalt |
|---|---|
| `App.xaml(.cs)` | Ablauf, Widgets, Tray, Hotkeys, Auto-Sperre, Styles |
| `Desktop.cs` | Desktop-Ebene (Z-Reihenfolge, Erkennung von Vollbild-Fenstern) + Basis aller Widgets |
| `Widgets.cs` | Label, Uhr, Kalender, Audio-Welle, Dock |
| `SettingsWindow` | Einstellungen |
| `BootWindow` / `LockWindow` / `LauncherWindow` | Start-Animation, Sperrbildschirm, Startmenü |
| `Config.cs` | Einstellungen (JSON), PIN-Hash (PBKDF2), Autostart |
| `Shell.cs` | Theme, App-Liste, Icons, Hintergrund |
| `KeyboardHook.cs` / `Native.cs` | Win32-Schnittstellen |
