# FancyEngine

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

| **Desktop-Apps** | Einzelne Apps als Symbol-Widgets, statt der normalen Windows-Desktopsymbole |
| **Release-Countdown** | Countdown mit eigenem Wallpaper (z. B. Silver Palace): Tage, Stunden, Minuten, Sekunden |

### Fest im Desktop verankert (ab 0.3)

Auf Windows 11 24H2+ werden Widgets und Video-Hintergrund echte Kindfenster des Windows-Desktops (Progman) –
genau wie die Desktopsymbole. Kein Overlay, nie über anderen Fenstern, Win+D zeigt sie sofort.
Abschaltbar unter Einstellungen → Desktop → **Fest im Desktop verankern** (dann gilt der bisherige Modus).

### Startmenü & Benachrichtigungen (ab 0.3)

- **Startmenü im Vollbild**: Acryl-Glas über dem Desktop, angeheftete Apps, alle Apps als Kacheln, Suche mit Pfeiltasten,
  Schnellzugriff (Nicht stören, Anordnen, Hintergrund) und Mitteilungen.
- **Eigene Benachrichtigungen**: FancyEngine liest die Windows-Mitteilungen mit und zeigt sie als Glas-Banner oben rechts.
  Die Windows-Banner schaltest du selbst unter Einstellungen → System → Benachrichtigungen aus („Banner anzeigen“) –
  die Mitteilungszentrale bleibt an, damit FancyEngine sie sieht.

### Bauen

GitHub Actions baut bei jedem Push (`.github/workflows/build.yml`), Ergebnis als Artefakt `FancyEngine-win-x64`.
Lokal: `dotnet publish -c Release -r win-x64 --self-contained false -o publish` (.NET 9 SDK).

Jedes Widget lässt sich **ein- und ausschalten, verschieben, in der Größe ändern und transparenter machen**.
Dazu Einstellungen → **Widgets anordnen** (oder Tray-Menü). Dann gilt:

- **Ziehen** verschiebt das Widget.
- **Ecke ziehen** oder **Mausrad** ändert die Größe.

### Desktop-Apps

FancyEngine blendet die normalen Windows-Desktopsymbole aus. Das ist derselbe Schalter wie *Rechtsklick → Ansicht → Desktopsymbole anzeigen*; beim Beenden kommen sie wieder.
Unter Einstellungen → **Desktop-Apps** legst du nur die Apps auf den Desktop, die du willst:

- einzeln aus deinen bisherigen Desktopsymbolen,
- alle auf einmal,
- jede andere installierte App,
- oder eine beliebige Datei.

Jede App ist ein eigenes Widget, das du frei platzieren kannst.

### Lautstärke (ab 0.4)

Einstellungen → **Lautstärke**: Headset/Lautsprecher, jede App einzeln und das Mikrofon samt Mikrofon-Verstärkung (Boost).
- **Alles auf Maximum**: alle Ausgabegeräte, alle Apps und alle Mikrofone auf 100 %, Boost auf Maximum, Stummschaltung aus.
- **Automatisch**: Ton und/oder Mikrofon dauerhaft auf Maximum halten; Windows-Absenkung bei Anrufen abschalten.

## Außerdem

- **Einstellungen** mit Seitenleiste: Desktop, Dock, Aussehen (Akzentfarbe, Schrift), Sperrbildschirm, Start-Animation, System. Jede Änderung gilt sofort.
- **Start-Animation**: Eine Leuchtlinie wächst zur Welle, dein Name baut sich Buchstabe für Buchstabe auf. Optional läuft stattdessen ein eigenes Video – das wird schon beim Start im Hintergrund geöffnet und bleibt bereit, damit die Animation **ohne Verzögerung** kommt.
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
- Icons werden zwischengespeichert, der Sperrbildschirm-Blur wird nur einmal berechnet, und nach Animationen gibt FancyEngine Arbeitsspeicher frei.
- Das Intro-Fenster wird **einmal** aufgebaut und bleibt bereit (Video geöffnet, angehalten). Deshalb steht die Start-Animation schon rund 0,7 s nach dem Programmstart auf dem Bildschirm und kommt danach in etwa 30 ms – ein zweiter Start von FancyEngine.exe reagiert in unter 100 ms, ohne dass die App neu hochfährt. Ein laufender FancyEngine-Prozess hält dafür Fenster und Video im Speicher.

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
- `--intro`: Spielt die Start-Animation in der bereits laufenden FancyEngine ab – ohne neue Instanz und ohne Wartezeit (z. B. als Verknüpfung auf dem Desktop).
- `--preview <ordner>`: Zeichnet Widgets, Einstellungsseiten und Start-Animation als PNG (zum Entwickeln).

## Sicherheit

Der Sperrbildschirm ist ein **Komfort-Schutz** und ersetzt nicht die Windows-Anmeldung, denn `Strg+Alt+Entf` lässt sich bewusst nicht blockieren.

**PIN vergessen?** `Strg+Alt+Entf` → Task-Manager → FancyEngine beenden und anschließend `%APPDATA%\FancyEngine\settings.json` löschen.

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
